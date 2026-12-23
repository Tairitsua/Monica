using System.Collections.Concurrent;
using System.Globalization;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.ApplicationRoles;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.HostedService.Models;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.Modules;
using Monica.Locker.Leases;

namespace Monica.JobScheduler.Services.Support;

/// <summary>
/// Runs owner scheduling and independent scope recovery/history loops. Durable coordinator leases suppress replica
/// duplication; each coordinated mutation validates its grant before locking job state. Maintenance includes owners
/// no longer present on any running host. Manual hosts retain their isolated catalog without background loops.
/// </summary>
internal sealed class JobSchedulingHostedService(
    IJobSchedulerStore store,
    IReadOnlyList<JobOwnerSnapshot> snapshots,
    JobSchedulerRuntimeState runtimeState,
    TimeProvider timeProvider,
    IOptions<ModuleJobSchedulerOption> schedulerOptions,
    IObservableInstanceRegistry observableRegistry,
    IOptions<ModuleHostedServiceOption> hostedServiceOptions,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<JobSchedulingHostedService> logger,
    ITypeActivationPolicy? activation = null,
    HistoryCleanupLeaseStore? historyCleanupLeases = null,
    IMeterFactory? meterFactory = null,
    IRoleHealthStateProvider? roleHealth = null)
    : MoBackgroundService(observableRegistry, hostedServiceOptions, serviceScopeFactory, logger), IRoleLifecycleParticipant
{
    private readonly ModuleJobSchedulerOption _options = schedulerOptions.Value;
    private readonly ConcurrentDictionary<string, LeaseCoordinator> _ownerCoordinators = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RoleWorkAdmission> _ownerAdmissions = new(StringComparer.Ordinal);
    private readonly LeaseCoordinator _coordinators = new(store.CoordinatorLeases,
        schedulerOptions.Value.WorkerInstanceId, timeProvider, logger, CoordinatorOptions(schedulerOptions.Value), meterFactory);
    private readonly Dictionary<string, (string Grant, DateTimeOffset NextSync)> _publications = new(StringComparer.Ordinal);
    private readonly LeaseCoordinator? _historyCoordinator = historyCleanupLeases is null ? null : new(
        historyCleanupLeases.Store, schedulerOptions.Value.WorkerInstanceId, timeProvider, logger,
        CoordinatorOptions(schedulerOptions.Value), meterFactory);
    private readonly object _readinessLock = new();
    private enum Plane { Scheduling, Recovery, History }
    private bool _schedulingReady;
    private bool _recoveryReady;
    private JobId? _cleanupAfterJob;
    private DateTimeOffset _nextCleanupUtc;
    private int _nextMaterializationOwnerIndex;
    private bool _manualCatalogInitialized;

    private static LeaseCoordinatorOptions CoordinatorOptions(ModuleJobSchedulerOption options) => new()
    {
        Duration = options.CoordinatorLeaseDuration, StandbyInterval = options.SchedulingPollInterval,
        OperationTimeout = TimeSpan.FromTicks(Math.Min(options.StoreOperationTimeout.Ticks, options.CoordinatorLeaseDuration.Ticks / 4))
    };

    public override string? ServiceGroupId => nameof(ModuleJobScheduler);

    protected override Task OnStartingAsync(CancellationToken cancellationToken) =>
        _options.AutonomousWork ? Task.CompletedTask : ScheduleAsync(cancellationToken);

    protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (_options.AutonomousWork)
                await Task.WhenAll(
                    RunLoopAsync(Plane.Scheduling, ScheduleAsync, stoppingToken),
                    RunLoopAsync(Plane.Recovery, RecoverAsync, stoppingToken),
                    RunLoopAsync(Plane.History, CleanupHistoryAsync, stoppingToken));
        }
        finally
        {
            // Stop both authorities before awaiting either provider. A failing advisory backend must not keep
            // the scheduler's database roles alive after its protected work has drained.
            _coordinators.Dispose();
            _historyCoordinator?.Dispose();
            await Task.WhenAll(_ownerCoordinators.Values.Select(owner => owner.DisposeAsync().AsTask())
                .Append(_coordinators.DisposeAsync().AsTask())
                .Append(_historyCoordinator?.DisposeAsync().AsTask() ?? Task.CompletedTask));
        }
    }

    public override void Dispose()
    {
        foreach (var owner in _ownerCoordinators.Values) owner.Dispose();
        _coordinators.Dispose();
        _historyCoordinator?.Dispose();
        base.Dispose();
    }

    private async Task RunLoopAsync(Plane plane, Func<CancellationToken, Task> cycle, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await cycle(stoppingToken);
                ReportCycle(plane, null);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                ReportCycle(plane, exception);
            }
            var delay = _options.SchedulingPollInterval * (0.9 + Random.Shared.NextDouble() * 0.1);
            await Task.Delay(delay, timeProvider, stoppingToken);
        }
    }

    private void ReportCycle(Plane plane, Exception? failure)
    {
        lock (_readinessLock)
        {
            switch (plane)
            {
                case Plane.Scheduling: _schedulingReady = failure is null; break;
                case Plane.Recovery: _recoveryReady = failure is null; break;
                case Plane.History:
                    runtimeState.CleanupWarning = failure is null ? null : $"History cleanup: {failure.Message}";
                    break;
            }
            if (failure is not null)
            {
                if (plane != Plane.History) runtimeState.SetScheduling(false, $"{plane}: {failure.Message}");
                RecordState($"Scheduler {plane} cycle failed", HostedServiceState.Degraded, failure, LogLevel.Error);
                return;
            }
            if (!_schedulingReady || !_recoveryReady) return;

            if (!runtimeState.SchedulingReady)
                runtimeState.SetScheduling(true, $"Owner scheduling is active or standing by for {snapshots.Count} logical owner(s).");
            var warning = runtimeState.OwnerWarning ?? runtimeState.CleanupWarning;
            var state = warning is null ? HostedServiceState.Running : HostedServiceState.Degraded;
            if (RuntimeInfo.CurrentState != state)
                RecordState(warning ?? "Owner scheduling is active or standing by", state);
        }
    }

    internal async Task ScheduleAsync(CancellationToken cancellationToken)
    {
        var scopeKey = _options.SchedulerScopeKey;
        if (!_options.AutonomousWork)
        {
            if (_manualCatalogInitialized) return;
            foreach (var snapshot in snapshots)
            {
                using var admission = AdmitOwner(snapshot.OwnerKey);
                if (admission is not null) await store.SyncOwnerSnapshotAsync(snapshot, cancellationToken);
            }
            _manualCatalogInitialized = true;
            runtimeState.SetScheduling(true, "The isolated local catalog is ready; automatic scheduling and maintenance are held.");
            return;
        }
        // Custom activation policies can expose suspension without an application-model lifecycle publisher.
        if (roleHealth is null)
            foreach (var suspended in activation?.SuspendedWorkloadOwners ?? [])
                await RetireOwnerAsync(suspended, cancellationToken).ConfigureAwait(false);
        var budget = _options.MaxRecurringMaterializationsPerCycle;
        var available = false;
        List<string>? failures = null;
        for (var visited = 0; visited < snapshots.Count; visited++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = snapshots[(_nextMaterializationOwnerIndex + visited) % snapshots.Count];
            var ownerKey = snapshot.OwnerKey;
            using var admission = AdmitOwner(ownerKey);
            if (admission is null) continue;
            try
            {
                var coordinator = _ownerCoordinators.GetOrAdd(ownerKey, _ => new LeaseCoordinator(
                    store.CoordinatorLeases, _options.WorkerInstanceId, timeProvider, Logger, CoordinatorOptions(_options), meterFactory));
                var context = await coordinator.GetAsync(new LeaseResource(scopeKey,
                    JobCoordinatorLeaseAdapter.PREFIX + "owner:" + ownerKey), cancellationToken);
                if (IsSuspended(ownerKey)) continue;
                if (context is not null)
                {
                    using var term = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context.StoppingToken);
                    var lease = JobCoordinatorLeaseAdapter.ToKey(context.Identity);
                    await SyncOwnerStateAsync(snapshot, lease, term.Token);
                    if (snapshot.HasRecurringJobs && budget > 0)
                        await MaterializeAsync(ownerKey, lease, term.Token);
                    runtimeState.RecordOwnerSchedulingWork(timeProvider.GetUtcNow());
                }
                available = true;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                (failures ??= []).Add($"{ownerKey}: {error.Message}");
                Logger.LogError(error, "Scheduling failed for owner {OwnerKey}", ownerKey);
            }
        }
        if (snapshots.Count > 0)
            _nextMaterializationOwnerIndex = (_nextMaterializationOwnerIndex + 1) % snapshots.Count;
        runtimeState.OwnerWarning = failures is null ? null : string.Join(" | ", failures);
        if (!available && failures is not null)
            throw new InvalidOperationException($"All eligible scheduler owners failed. {runtimeState.OwnerWarning}");

        async Task MaterializeAsync(string ownerKey, JobCoordinatorLeaseKey lease, CancellationToken token)
        {
            // The budget is shared even if this owner fails after committing some occurrences.
            var due = await store.GetDueRecurringSchedulesAsync(scopeKey, ownerKey, budget, token);
            foreach (var cursor in due)
            {
                if (IsSuspended(ownerKey)) return;
                token.ThrowIfCancellationRequested();
                var occurrence = cursor.NextOccurrenceUtc!.Value;
                var result = await store.TryMaterializeRecurringOccurrenceAsync(new RecurringOccurrenceMaterialization
                {
                    CoordinatorLease = lease, CursorKey = cursor.Key, ExpectedVersion = cursor.Version,
                    ExpectedOccurrenceUtc = occurrence, InstanceId = CreateRecurringInstanceId(cursor.Key, occurrence)
                }, token);
                if (result.Status == RecurringMaterializationStatus.Materialized) budget--;
            }
        }
    }

    internal async Task RecoverAsync(CancellationToken cancellationToken)
    {
        if (!_options.AutonomousWork) return;
        var context = await GetCoordinatorAsync("maintenance", cancellationToken);
        if (context is null) return;
        using var term = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context.StoppingToken);
        cancellationToken = term.Token;
        var lease = JobCoordinatorLeaseAdapter.ToKey(context.Identity);
        await store.RecoverExpiredLeasesAsync(new ExpiredLeaseRecoveryRequest
        {
            SchedulerScopeKey = _options.SchedulerScopeKey,
            CoordinatorLease = lease,
            MaxCount = _options.MaxExpiredLeaseRecoveriesPerCycle,
            RetryDelay = _options.ExecutionRetryDelay,
            MaxLeaseLossesBeforeFailure = _options.MaxLeaseLossesBeforeFailure
        }, cancellationToken);
        runtimeState.RecordLeaseRecoveryWork(timeProvider.GetUtcNow());
    }

    private bool IsSuspended(string ownerKey) => activation?.SuspendedWorkloadOwners.Contains(ownerKey) == true;

    private RoleWorkAdmission.Lease? AdmitOwner(string ownerKey)
    {
        var lease = _ownerAdmissions.GetOrAdd(ownerKey, static _ => new()).TryEnter();
        if (!IsSuspended(ownerKey)) return lease;
        lease?.Dispose();
        return null;
    }

    public Task OnRoleQuarantinedAsync(string roleId, CancellationToken cancellationToken)
    {
        var owner = roleHealth?.GetSnapshot().Roles.Single(role => role.RoleId == roleId).WorkloadOwner;
        return owner is null ? Task.CompletedTask : RetireOwnerAsync(owner, cancellationToken);
    }

    private async Task RetireOwnerAsync(string owner, CancellationToken cancellationToken)
    {
        await _ownerAdmissions.GetOrAdd(owner, static _ => new()).CloseAndDrainAsync().WaitAsync(cancellationToken);
        if (_ownerCoordinators.TryGetValue(owner, out var coordinator))
            await coordinator.DisposeAsync();
    }

    private async Task SyncOwnerStateAsync(JobOwnerSnapshot snapshot, JobCoordinatorLeaseKey lease,
        CancellationToken cancellationToken)
    {
        if (_publications.TryGetValue(snapshot.OwnerKey, out var last)
            && last.Grant == lease.LeaseToken && timeProvider.GetUtcNow() < last.NextSync) return;

        await store.SyncOwnerSnapshotAsync(snapshot with { CoordinatorLease = lease }, cancellationToken);
        _publications[snapshot.OwnerKey] = (lease.LeaseToken, timeProvider.GetUtcNow().Add(_options.SnapshotSyncInterval));
    }

    private Task<LeaseContext?> GetCoordinatorAsync(string partition, CancellationToken cancellationToken) =>
        _coordinators.GetAsync(new LeaseResource(_options.SchedulerScopeKey,
            JobCoordinatorLeaseAdapter.PREFIX + partition), cancellationToken);

    internal async Task CleanupHistoryAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!_options.AutonomousWork || !_options.EnableHistoryCleanup || now < _nextCleanupUtc) return;
        var context = _historyCoordinator is null
            ? await GetCoordinatorAsync("maintenance", cancellationToken)
            : await _historyCoordinator.GetAsync(new LeaseResource(_options.HistoryCleanupLeaseStore!.Scope,
                $"jobscheduler:history:{_options.SchedulerScopeKey}"), cancellationToken);
        if (context is null) return;
        using var term = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context.StoppingToken);
        cancellationToken = term.Token;
        var lease = _historyCoordinator is null ? JobCoordinatorLeaseAdapter.ToKey(context.Identity) : null;
        var result = await store.CleanupHistoryAsync(new JobHistoryCleanupRequest
        {
            SchedulerScopeKey = _options.SchedulerScopeKey, CoordinatorLease = lease,
            AfterJob = _cleanupAfterJob, MaxDeletions = _options.MaxHistoryDeletionsPerCycle,
            MaxRetainedOrphanedExecutions = _options.MaxRetainedOrphanedExecutions
        }, cancellationToken);
        _cleanupAfterJob = result.CompletedScan ? null : result.LastScannedJob;
        runtimeState.RecordHistoryCleanupWork(timeProvider.GetUtcNow());
        _nextCleanupUtc = result.CompletedScan ? now.Add(_options.HistoryCleanupInterval) : now;
        if (result.CompletedScan)
        {
            Logger.LogInformation(
                "Scheduler history cleanup scan completed for scope {SchedulerScopeKey} by {WorkerInstanceId}; next scan at {NextCleanupUtc}.",
                _options.SchedulerScopeKey, _options.WorkerInstanceId, _nextCleanupUtc);
        }
    }

    internal static string CreateRecurringInstanceId(
        RecurringScheduleCursorKey key,
        DateTimeOffset occurrence)
    {
        var payload = new StringBuilder()
            .AppendLengthPrefixed(key.SchedulerScopeKey)
            .AppendLengthPrefixed(key.OwnerKey)
            .AppendLengthPrefixed(key.JobKey)
            .Append('|')
            .Append(occurrence.UtcTicks.ToString(CultureInfo.InvariantCulture))
            .ToString();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }
}

file static class StringBuilderExtensions
{
    public static StringBuilder AppendLengthPrefixed(this StringBuilder builder, string value)
    {
        return builder.Append(value.Length).Append(':').Append(value);
    }
}
