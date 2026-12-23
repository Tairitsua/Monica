using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Persistence.Services;
using Monica.Locker.EfCore;
using Monica.Locker.Leases;

namespace Monica.Repository.Outbox.Services;

internal interface IOutboxStorage
{
    RepositoryOutboxOptions Options { get; }
    Task<OutboxStoreIdentity> GetIdentityAsync(CancellationToken cancellationToken);
    OutboxDeliverySignal[] Signals { get; }
    Task<OutboxDrainResult> DrainAsync(OutboxRoleAdmission admission, int maximumMessages, CancellationToken cancellationToken,
        OutboxDeliverySignal? loop = null);
    LeaseCoordinator CreateMaintenanceCoordinator();
    Task<LeaseResource> GetMaintenanceResourceAsync(CancellationToken cancellationToken);
    Task<int> CleanupAsync(OutboxRoleAdmission admission, CancellationToken cancellationToken);
    Task<int> CleanupAsync(OutboxRoleAdmission admission, LeaseIdentity identity, CancellationToken cancellationToken);
    Task<OutboxStoreStatus> GetStatusAsync(CancellationToken cancellationToken);
}

internal readonly record struct OutboxDrainResult(int Claimed, int Delivered);
internal sealed record OutboxStoreStatus(int PendingCount, DateTime? OldestPendingAtUtc, string? LastError);

// One physical store owns claim capacity, table resolution and maintenance. The caller supplies role admission.
internal sealed partial class OutboxStorage<TDbContext>(IServiceScopeFactory scopes, TimeProvider time,
    RepositoryOutboxOptions options, OutboxDeliverySignal[] signals, ILogger<OutboxDispatcher<TDbContext>> logger, IDbContextFactory<TDbContext> contextFactory,
    IExclusiveLeaseStore? maintenanceLeaseStore, IMeterFactory? meterFactory,
    SharedOutboxBinding<TDbContext>? declaredStore = null) : IOutboxStorage
    where TDbContext : RepositoryDbContext<TDbContext>
{
    public RepositoryOutboxOptions Options { get; } = options;
    public OutboxDeliverySignal[] Signals { get; } = signals;
    private readonly RelationalLeaseStore<TDbContext> _leases = new(contextFactory, time,
        options.MaintenanceLease.OperationTimeout);
    private readonly IExclusiveLeaseStore? _maintenanceLeases = (options.MaintenanceLeaseStore, maintenanceLeaseStore) switch
    {
        (null, null) => null,
        (not null, not null) => maintenanceLeaseStore,
        _ => throw new ArgumentException("External maintenance requires both a lease-store selection and its resolved singleton store.")
    };
    private readonly string _holder = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private LeaseResource? _maintenanceResource;
    private bool _cleanInboxNext;
    private (string Schema, string Table)? _tableLocation;
    public LeaseCoordinator CreateMaintenanceCoordinator() => new(_maintenanceLeases ?? _leases, _holder, time, logger,
        Options.MaintenanceLease, meterFactory);

    public async Task<OutboxStoreIdentity> GetIdentityAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        var location = await GetTableLocationAsync(db, cancellationToken);
        declaredStore?.ObserveStore(db);
        return OutboxStoreIdentity.FromConnection(db.Database.ProviderName!, connection, location.Schema, location.Table);
    }

    public async Task<LeaseResource> GetMaintenanceResourceAsync(CancellationToken cancellationToken)
    {
        if (_maintenanceResource is { } resource) return resource;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var (schema, table) = await GetTableLocationAsync(db, cancellationToken);
        var prefix = Options.MaintenanceLeaseStore is null ? "maintenance" : "outbox:maintenance";
        resource = new LeaseResource(Options.MaintenanceLeaseStore?.Scope ?? "outbox",
            $"{prefix}:{schema.Length}:{schema}:{table.Length}:{table}");
        _maintenanceResource = resource;
        return resource;
    }

    private async Task<(string Schema, string Table)> GetTableLocationAsync(TDbContext db, CancellationToken cancellationToken)
    {
        if (_tableLocation is { } location) return location;
        var model = db.Model.FindEntityType(typeof(OutboxMessage))!;
        var table = model.GetTableName()!;
        var schema = model.GetSchema() ?? string.Empty;
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.Ordinal) || provider.Contains("Gauss", StringComparison.Ordinal))
        {
            // Resolve search_path once so different context CLR types protecting the same physical table contend.
            var name = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(table, model.GetSchema());
            schema = await ReadStoreScalarAsync<string>(db, """
                SELECT namespace.nspname::text AS "Value" FROM pg_catalog.pg_class AS relation
                JOIN pg_catalog.pg_namespace AS namespace ON namespace.oid = relation.relnamespace
                WHERE relation.oid = to_regclass(@table)
                """, cancellationToken, ("table", name));
        }
        location = (schema, table);
        _tableLocation = location;
        return location;
    }

    // Store metadata and clock reads are not entity queries. Use the owned connection directly so query
    // compilers for sharded business models do not attempt to route a scalar as an unmapped DbSet.
    private static async Task<TResult> ReadStoreScalarAsync<TResult>(TDbContext db, string sql,
        CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = sql;
            if (db.Database.GetCommandTimeout() is { } timeout) command.CommandTimeout = timeout;
            foreach (var (name, value) in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            return await command.ExecuteScalarAsync(cancellationToken) is TResult result
                ? result : throw new InvalidOperationException("The Outbox store did not return the expected metadata or clock value.");
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<int> CleanupAsync(OutboxRoleAdmission admission, CancellationToken cancellationToken)
    {
        admission.EnsureAvailable();
        await using var coordinator = CreateMaintenanceCoordinator();
        var context = await coordinator.GetAsync(await GetMaintenanceResourceAsync(cancellationToken), cancellationToken);
        if (context is null) return 0;
        using var term = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context.StoppingToken);
        return await CleanupAsync(admission, context.Identity, term.Token);
    }

    public async Task<int> CleanupAsync(OutboxRoleAdmission admission, LeaseIdentity identity, CancellationToken cancellationToken)
    {
        admission.EnsureAvailable();
        if (identity.Resource != await GetMaintenanceResourceAsync(cancellationToken))
            throw new ArgumentException("The lease must identify this physical outbox table's maintenance role.", nameof(identity));
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        db.Database.SetCommandTimeout(Options.MaintenanceLease.OperationTimeout);
        var now = time.GetUtcNow().UtcDateTime;
        var cutoff = now - Options.DeliveredRetention;
        var rows = db.Set<OutboxMessage>();
        // The existing delivery index starts with DeliveredAtUtc. Ordering by Sequence instead
        // can force primary-key scans through retained rows or an extra sort of expired rows.
        var keys = rows
            .Where(x => x.DeliveredAtUtc != null && x.DeliveredAtUtc < cutoff)
            .OrderBy(x => x.DeliveredAtUtc).Select(x => x.Sequence)
            .Take(Options.CleanupBatchSize);
        var outbox = rows.Where(x => keys.Contains(x.Sequence));
        IQueryable<InboxReceipt>? inbox = null;
        if (Options.InboxRetention is { } retention)
        {
            var receivedBefore = now - retention;
            inbox = db.Set<InboxReceipt>().Where(x => x.ReceivedAtUtc < receivedBefore)
                .OrderBy(x => x.ReceivedAtUtc).Take(Options.CleanupBatchSize);
        }

        var started = time.GetTimestamp();
        var deleted = 0;
        var moreOutbox = true;
        // Alternate tables across passes too, even when one batch consumes the entire budget.
        do
        {
            if (inbox is not null && (_cleanInboxNext || !moreOutbox))
            {
                var count = await DeleteBatchAsync(inbox);
                deleted += count;
                if (count < Options.CleanupBatchSize) inbox = null;
                _cleanInboxNext = false;
            }
            else
            {
                var count = await DeleteBatchAsync(outbox);
                deleted += count;
                moreOutbox = count == Options.CleanupBatchSize;
                _cleanInboxNext = inbox is not null;
            }
        } while ((moreOutbox || inbox is not null) && time.GetElapsedTime(started) < Options.CleanupTimeBudget);
        return deleted;

        async Task<int> DeleteBatchAsync<TEntity>(IQueryable<TEntity> batch) where TEntity : class
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(Options.MaintenanceLease.OperationTimeout);
            // External coordination is advisory: the single bounded DELETE is safe to repeat and commits itself.
            // A Redis read followed by a SQL write would not fence anything, so do not pretend to validate it here.
            await using var transaction = _maintenanceLeases is null
                ? await db.Database.BeginTransactionAsync(deadline.Token) : null;
            if (transaction is not null) await _leases.EnsureHeldAsync(db, identity, deadline.Token);
            var count = await batch.ExecuteDeleteAsync(deadline.Token);
            if (transaction is not null) await transaction.CommitAsync(deadline.Token);
            return count;
        }
    }

    public async Task<OutboxStoreStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Options.MaintenanceLease.OperationTimeout);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        db.Database.SetCommandTimeout(Options.MaintenanceLease.OperationTimeout);
        var rows = db.Set<OutboxMessage>().AsNoTracking();
        var pending = rows.Where(x => x.DeliveredAtUtc == null);
        var summary = await pending.GroupBy(_ => 1)
            .Select(group => new { Count = group.Count(), Oldest = group.Min(x => x.CreatedAtUtc) })
            .FirstOrDefaultAsync(deadline.Token);
        if (summary is null) return new OutboxStoreStatus(0, null, null);
        var error = await pending.Where(x => x.LastError != null)
            .OrderByDescending(x => x.Sequence).Select(x => x.LastError)
            .FirstOrDefaultAsync(deadline.Token);
        return new OutboxStoreStatus(summary.Count, summary.Oldest, error);
    }

}
