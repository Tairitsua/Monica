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

/// <summary>Publishes each local owner at startup, advances due cursors and coordinates scope maintenance.</summary>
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
    private readonly ConcurrentDictionary<string, RoleWorkAdmission> _ownerAdmissions = new(StringComparer.Ordinal);
    private readonly LeaseCoordinator _coordinators = new(store.CoordinatorLeases,
        schedulerOptions.Value.WorkerInstanceId, timeProvider, logger, CoordinatorOptions(schedulerOptions.Value), meterFactory);
    private readonly HashSet<string> _published = new(StringComparer.Ordinal);
    private readonly Counter<long>? _skipped = meterFactory?.Create(Metrics.JobExecutionWorkerMetricNames.MeterName)
        .CreateCounter<long>("monica.jobscheduler.occurrences.skipped", "occurrences");
    private TimeSpan _nextDelay;
    private readonly LeaseCoordinator? _historyCoordinator = historyCleanupLeases is null ? null : new(
        historyCleanupLeases.Store, schedulerOptions.Value.WorkerInstanceId, timeProvider, logger,
        CoordinatorOptions(schedulerOptions.Value), meterFactory);
    private readonly object _readinessLock = new();
    private enum Plane { Scheduling, Recovery, History }
    private bool _schedulingReady;
    private bool _recoveryReady;
    private JobId? _cleanupAfterJob;
    private DateTimeOffset _nextCleanupUtc;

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
            await Task.WhenAll(_coordinators.DisposeAsync().AsTask(),
                _historyCoordinator?.DisposeAsync().AsTask() ?? Task.CompletedTask);
        }
    }

    public override void Dispose()
    {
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
                if (plane == Plane.Scheduling) _nextDelay = _options.SchedulingPollInterval;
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
            if (plane == Plane.Scheduling)
                await runtimeState.WaitForScheduleAsync(_nextDelay, timeProvider, stoppingToken);
            else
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
                runtimeState.SetScheduling(true, $"Scheduling is active for {snapshots.Count} logical owner(s).");
            var warning = runtimeState.OwnerWarning ?? runtimeState.CleanupWarning;
            var state = warning is null ? HostedServiceState.Running : HostedServiceState.Degraded;
            if (RuntimeInfo.CurrentState != state)
                RecordState(warning ?? "Scheduling is active", state);
        }
    }

    internal async Task ScheduleAsync(CancellationToken cancellationToken)
    {
        List<string>? failures = null;
        var owners = new List<string>();
        foreach (var snapshot in snapshots)
        {
            var owner = snapshot.OwnerKey;
            if (IsSuspended(owner)) continue;
            if (!_published.Contains(owner))
            {
                using var admission = AdmitOwner(owner);
                if (admission is null) continue;
                try
                {
                    var result = await store.SyncOwnerSnapshotAsync(snapshot, cancellationToken);
                    _published.Add(owner);
                    if (result.Superseded)
                        Logger.LogInformation("Retaining the newer publication for owner {OwnerKey}", owner);
                }
                catch (Exception error) when (_options.AutonomousWork && !cancellationToken.IsCancellationRequested)
                {
                    (failures ??= []).Add($"{owner}: {error.Message}");
                    Logger.LogError(error, "Could not publish owner {OwnerKey}", owner);
                    continue;
                }
            }
            if (snapshot.HasRecurringJobs && !IsSuspended(owner)) owners.Add(owner);
        }

        if (!_options.AutonomousWork)
        {
            runtimeState.SetScheduling(true, "The isolated local catalog is ready. Automatic scheduling is disabled.");
            return;
        }

        if (owners.Count > 0)
        {
            var window = await store.GetScheduleWindowAsync(_options.SchedulerScopeKey, owners,
                _options.MaxRecurringMaterializationsPerCycle, cancellationToken);
            if (window.NextDelay is { } delay) WakeAfter(delay);
            foreach (var cursor in window.Due)
            {
                var owner = cursor.Key.OwnerKey;
                using var admission = AdmitOwner(owner);
                if (admission is null) continue;
                try
                {
                    var occurrence = cursor.NextOccurrenceUtc!.Value;
                    var result = await store.TryMaterializeRecurringOccurrenceAsync(new RecurringOccurrenceMaterialization
                    {
                        CursorKey = cursor.Key, ExpectedVersion = cursor.Version, ExpectedOccurrenceUtc = occurrence,
                        InstanceId = CreateRecurringInstanceId(cursor.Key, occurrence)
                    }, cancellationToken);
                    if (result.Status == RecurringMaterializationStatus.Materialized) runtimeState.WakeWorker();
                    if (result.Status == RecurringMaterializationStatus.Skipped)
                        _skipped?.Add(1, new KeyValuePair<string, object?>("owner", owner),
                            new KeyValuePair<string, object?>("job", cursor.Key.JobKey));
                    if (result.Cursor is { NextOccurrenceUtc: { } next } updated)
                        WakeAfter(next - updated.UpdatedAtUtc);
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested)
                {
                    (failures ??= []).Add($"{owner}: {error.Message}");
                    Logger.LogError(error, "Could not advance {OwnerKey}/{JobKey}", owner, cursor.Key.JobKey);
                }
            }
        }
        runtimeState.OwnerWarning = failures is null ? null : string.Join(" | ", failures);
        if (_published.Count == 0 && failures is not null)
            throw new InvalidOperationException($"All eligible scheduler owners failed. {runtimeState.OwnerWarning}");
        runtimeState.RecordOwnerSchedulingWork(timeProvider.GetUtcNow());
    }

    private void WakeAfter(TimeSpan delay)
    {
        if (delay >= _nextDelay) return;
        var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(10, 101));
        var target = (delay > TimeSpan.Zero ? delay : TimeSpan.Zero) + jitter;
        if (target < _nextDelay) _nextDelay = target;
    }

    internal async Task RecoverAsync(CancellationToken cancellationToken)
    {
        if (!_options.AutonomousWork) return;
        var context = await GetCoordinatorAsync("maintenance", cancellationToken);
        if (context is null) return;
        using var term = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context.StoppingToken);
        cancellationToken = term.Token;
        var recovered = await store.RecoverExpiredLeasesAsync(new ExpiredLeaseRecoveryRequest
        {
            SchedulerScopeKey = _options.SchedulerScopeKey,
            MaxCount = _options.MaxExpiredLeaseRecoveriesPerCycle,
            RetryDelay = _options.ExecutionRetryDelay,
            MaxLeaseLossesBeforeFailure = _options.MaxLeaseLossesBeforeFailure
        }, cancellationToken);
        if (recovered.Count > 0) runtimeState.WakeWorker();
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
        var result = await store.CleanupHistoryAsync(new JobHistoryCleanupRequest
        {
            SchedulerScopeKey = _options.SchedulerScopeKey,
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
