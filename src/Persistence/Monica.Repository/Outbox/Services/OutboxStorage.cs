using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Persistence.Services;

namespace Monica.Repository.Outbox.Services;

internal readonly record struct OutboxPass(int Claimed, int Delivered)
{
    internal bool ShouldContinue(int batchSize) => Claimed == batchSize && Delivered > 0;
}

internal interface IOutboxStorage
{
    RepositoryOutboxOptions Options { get; }
    Task<OutboxPass> DrainAsync(OutboxRoleAdmission admission, int maximumMessages, CancellationToken cancellationToken);
    Task<int> CleanupAsync(OutboxRoleAdmission admission, CancellationToken cancellationToken);
    Task<DateTime?> GetPendingHeadAsync(CancellationToken cancellationToken);
}

internal sealed partial class OutboxStorage<TDbContext>(IServiceScopeFactory scopes, TimeProvider time,
    RepositoryOutboxOptions options, ILogger<OutboxDispatcher<TDbContext>> logger, IDbContextFactory<TDbContext> contextFactory,
    IMeterFactory? meterFactory) : IOutboxStorage
    where TDbContext : RepositoryDbContext<TDbContext>
{
    public RepositoryOutboxOptions Options { get; } = options;
    private readonly Counter<long>? _claimed = meterFactory?.Create("Monica.Outbox").CreateCounter<long>("monica.outbox.claimed");
    private readonly Counter<long>? _delivered = meterFactory?.Create("Monica.Outbox").CreateCounter<long>("monica.outbox.delivered");

    public async Task<int> CleanupAsync(OutboxRoleAdmission admission, CancellationToken cancellationToken)
    {
        using var work = admission.AdmitDelivery();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = db.Set<OutboxMessage>();
        var cutoff = time.GetUtcNow().UtcDateTime - Options.DeliveredRetention;
        var expired = rows.Where(row => row.DeliveredAtUtc < cutoff);
        var keys = expired.OrderBy(row => row.DeliveredAtUtc).Select(row => row.Sequence).Take(Options.CleanupBatchSize);
        var sql = UsesNativeClaims(db) ? BuildCleanupSql(db) : null;
        var started = time.GetTimestamp();
        var deleted = 0;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = sql is null
                ? await expired.Where(row => keys.Contains(row.Sequence)).ExecuteDeleteAsync(cancellationToken)
                : await db.Database.ExecuteSqlRawAsync(sql, [cutoff, Options.CleanupBatchSize], cancellationToken);
            deleted += count;
            if (count < Options.CleanupBatchSize) break;
        } while (!admission.IsQuarantined && time.GetElapsedTime(started) < Options.CleanupTimeBudget);
        return deleted;
    }

    private static string BuildCleanupSql(TDbContext db)
    {
        var mapping = new OutboxSql(db);
        var sequence = mapping.Column(nameof(OutboxMessage.Sequence));
        var delivered = mapping.Column(nameof(OutboxMessage.DeliveredAtUtc));
        return $$"""
            DELETE FROM {{mapping.Table}} WHERE {{sequence}} IN (
                SELECT {{sequence}} FROM {{mapping.Table}}
                WHERE {{delivered}} < {0}
                ORDER BY {{delivered}} LIMIT {1} FOR UPDATE SKIP LOCKED
            )
            """;
    }

    public async Task<DateTime?> GetPendingHeadAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Set<OutboxMessage>().Where(x => x.DeliveredAtUtc == null)
            .OrderBy(x => x.Sequence).Select(x => (DateTime?)x.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
    }
}
