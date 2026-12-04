using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Modules;
using Monica.Locker.Leases;

namespace Monica.Repository.Outbox.Services;

internal sealed class OutboxWorker(
    IObservableInstanceRegistry registry,
    IOptions<ModuleHostedServiceOption> hostedOptions,
    IServiceScopeFactory scopes,
    ILogger<OutboxWorker> logger,
    TimeProvider time,
    IEnumerable<IOutboxStore> stores)
    : MoBackgroundService(registry, hostedOptions, scopes, logger)
{
    private readonly IOutboxStore[] _contributions = stores.ToArray();
    private IOutboxStore[][] _storeGroups = [];

    public override string ServiceName => "MonicaOutbox";

    protected override async Task OnStartingAsync(CancellationToken cancellationToken)
    {
        var selected = new List<IOutboxStore[]>();
        var identities = new HashSet<OutboxStoreIdentity>();
        foreach (var group in _contributions.Where(store => !store.Admission.IsQuarantined && store.Storage.Options.SharedStoreKey is not null)
                     .GroupBy(store => store.Storage.Options.SharedStoreKey, StringComparer.Ordinal))
        {
            var stores = group.Select(member => member.Storage).Distinct().ToArray();
            var owner = stores[0];
            var identity = await owner.GetIdentityAsync(cancellationToken);
            foreach (var other in stores.Skip(1))
            {
                if (OutboxStorePolicy.From(other.Options) != OutboxStorePolicy.From(owner.Options))
                    throw new InvalidOperationException($"Shared Outbox '{group.Key}' has conflicting delivery or maintenance policies.");
                if (await other.GetIdentityAsync(cancellationToken) != identity)
                    throw new InvalidOperationException($"Shared Outbox '{group.Key}' maps to different physical stores.");
            }
            if (!identities.Add(identity))
                throw new InvalidOperationException("The same physical Outbox is registered under different shared store keys.");
            selected.Add(group.ToArray());
        }
        selected.AddRange(_contributions.Where(store => store.Storage.Options.SharedStoreKey is null)
            .Select(store => new[] { store }));
        _storeGroups = selected.ToArray();
    }

    protected override Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
        => Task.WhenAll(_storeGroups.Select(group => RunStoreGroupAsync(group, stoppingToken)));

    private async Task RunStoreGroupAsync(IOutboxStore[] group, CancellationToken stoppingToken)
    {
        foreach (var store in group)
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (!store.Admission.IsQuarantined) await RunStoreAsync(store, stoppingToken);
            if (store.Admission.IsQuarantined) await store.Admission.DrainAsync(stoppingToken);
        }
    }

    private async Task RunStoreAsync(IOutboxStore store, CancellationToken stoppingToken)
    {
        OutboxStoreStatus? previousStatus = null;
        await using var coordinator = store.Storage.CreateMaintenanceCoordinator();
        // Each operation owns a fresh scope. Slow maintenance or another context's transport
        // must not hold up delivery. The host awaits all loops during shutdown.
        await Task.WhenAll(
            DeliverAsync(store, stoppingToken),
            RunMaintenanceAsync(store, coordinator, store.Storage.Options.CleanupInterval, "cleanup", async (identity, token) =>
            {
                var cleaned = await store.Storage.CleanupAsync(store.Admission, identity, token);
                if (cleaned != 0)
                    RecordState($"{store.StoreName}: pruned {cleaned} acknowledged outbox messages", logLevel: LogLevel.Debug);
            }, stoppingToken),
            RunMaintenanceAsync(store, coordinator, store.Storage.Options.StatusInterval, "status sampling", async (_, token) =>
            {
                var status = await store.Storage.GetStatusAsync(token);
                ReportStatus(store, status, previousStatus);
                previousStatus = status;
            }, stoppingToken));
    }

    private async Task DeliverAsync(IOutboxStore store, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested && !store.Admission.IsQuarantined)
        {
            var delivered = 0;
            try
            {
                delivered = await store.Storage.DrainAsync(store.Admission, store.Storage.Options.BatchSize, stoppingToken);
                if (delivered != 0)
                    RecordState($"{store.StoreName}: delivered {delivered} outbox messages", logLevel: LogLevel.Debug);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Monica.Core.ApplicationRoles.RoleUnavailableException) when (store.Admission.IsQuarantined)
            {
                return;
            }
            catch (Exception exception)
            {
                RecordState($"{store.StoreName}: outbox scan failed; retrying after its polling interval",
                    exception: exception, logLevel: LogLevel.Error);
            }

            if (delivered < store.Storage.Options.BatchSize)
                await Task.WhenAny(Task.Delay(store.Storage.Options.PollInterval, time, stoppingToken), store.Admission.QuarantineStarted);
            else
                await Task.Yield();
        }
    }

    private async Task RunMaintenanceAsync(IOutboxStore store, LeaseCoordinator coordinator, TimeSpan interval, string operation,
        Func<LeaseIdentity, CancellationToken, Task> action, CancellationToken stoppingToken)
    {
        var delay = interval;
        while (!stoppingToken.IsCancellationRequested && !store.Admission.IsQuarantined)
        {
            // Maintenance has its own cadence and does not scan the database at host startup.
            await Task.WhenAny(Task.Delay(delay, time, stoppingToken), store.Admission.QuarantineStarted);
            if (store.Admission.IsQuarantined || stoppingToken.IsCancellationRequested) return;
            LeaseContext? context = null;
            try
            {
                context = await coordinator.GetAsync(await store.Storage.GetMaintenanceResourceAsync(stoppingToken), stoppingToken);
                if (context is null)
                {
                    delay = store.Storage.Options.MaintenanceLease.StandbyInterval;
                    continue;
                }
                delay = interval;
                using var term = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, context.StoppingToken);
                await action(context.Identity, term.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (context?.StoppingToken.IsCancellationRequested == true)
            {
                delay = store.Storage.Options.MaintenanceLease.StandbyInterval;
            }
            catch (Monica.Core.ApplicationRoles.RoleUnavailableException) when (store.Admission.IsQuarantined)
            {
                return;
            }
            catch (Exception exception)
            {
                RecordState($"{store.StoreName}: outbox {operation} failed; retrying after its maintenance interval",
                    exception: exception, logLevel: LogLevel.Error);
            }
        }
    }

    private void ReportStatus(IOutboxStore store, OutboxStoreStatus status, OutboxStoreStatus? previousStatus)
    {
        if (status.PendingCount == 0)
        {
            if (previousStatus?.PendingCount > 0)
                RecordState($"{store.StoreName}: no pending outbox messages", logLevel: LogLevel.Debug);
            return;
        }
        var age = status.OldestPendingAtUtc is { } oldest ? time.GetUtcNow().UtcDateTime - oldest : TimeSpan.Zero;
        RecordState($"{store.StoreName}: {status.PendingCount} pending outbox messages; oldest {age:g}; " +
            (status.LastError is null ? "no delivery failure" : $"last failure: {status.LastError}"),
            logLevel: status.LastError is null ? LogLevel.Debug : LogLevel.Warning);
    }
}
