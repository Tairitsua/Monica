using System.Diagnostics.Metrics;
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
using Monica.JobScheduler.Metrics;
using Monica.Modules;

namespace Monica.JobScheduler.Services.Support;

/// <summary>Each slot owns one physical attempt, including its cancellation callbacks and outstanding store calls.</summary>
internal sealed class JobExecutionWorkerHostedService(
    IJobSchedulerStore store,
    IReadOnlyList<JobOwnerSnapshot> snapshots,
    JobOrchestrator orchestrator,
    JobSchedulerRuntimeState runtimeState,
    TimeProvider timeProvider,
    IOptions<ModuleJobSchedulerOption> schedulerOptions,
    IObservableInstanceRegistry observableRegistry,
    IOptions<ModuleHostedServiceOption> hostedServiceOptions,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<JobExecutionWorkerHostedService> logger,
    IMeterFactory? meterFactory = null,
    ITypeActivationPolicy? activation = null,
    IRoleHealthStateProvider? roleHealth = null)
    : MoBackgroundService(observableRegistry, hostedServiceOptions, serviceScopeFactory, logger), IRoleLifecycleParticipant
{
    private readonly ModuleJobSchedulerOption _options = schedulerOptions.Value;
    private readonly JobExecutionWorkerMetrics? _metrics = meterFactory is null ? null : new(meterFactory);
    private readonly LocalOwner[] _owners = snapshots.Where(owner => owner.Declarations.Count != 0)
        .Select(owner => new LocalOwner(owner.OwnerKey,
            owner.Declarations.ToDictionary(job => job.JobKey, StringComparer.Ordinal))).ToArray();
    private readonly SemaphoreSlim _probe = new(1, 1);
    private readonly CancellationTokenSource _deadline = new();
    private int _nextOwner;
    private int _idleRounds;

    public override string? ServiceGroupId => nameof(ModuleJobScheduler);

    protected override Task OnStoppingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.Register(static state => ((CancellationTokenSource)state!).Cancel(), _deadline);
        runtimeState.SetWorker(false, "Worker is stopping.");
        return Task.CompletedTask;
    }

    protected override Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
    {
        runtimeState.WorkerCapacity = _options.WorkerConcurrency;
        return Task.WhenAll(Enumerable.Range(0, _options.WorkerConcurrency).Select(_ => RunSlotAsync(stoppingToken)));
    }

    private async Task RunSlotAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var claim = await WaitForClaimAsync(stoppingToken);
                using (claim.Admission)
                {
                    runtimeState.ChangeInFlight(1);
                    try { await ExecuteLeaseAsync(claim.Lease, stoppingToken, claim.Started); }
                    finally
                    {
                        runtimeState.ChangeInFlight(-1);
                        runtimeState.WakeWorker();
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                logger.LogError(error, "Job worker slot failed");
                await Task.Delay(_options.WorkerPollInterval, timeProvider, stoppingToken);
            }
        }
    }

    private async Task<Claim> WaitForClaimAsync(CancellationToken token)
    {
        // One idle reader per process. As soon as it leaves with a lease, the next free slot may probe.
        await _probe.WaitAsync(token);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var claim = await TryClaimAsync(token);
                    if (!token.IsCancellationRequested && runtimeState.SetWorker(true, $"Worker available for {_owners.Length} owners."))
                        RecordState("Worker connected", HostedServiceState.Running);
                    if (claim is not null)
                    {
                        _idleRounds = 0;
                        return claim;
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    if (runtimeState.SetWorker(false, error.Message))
                        RecordState("Queue probe failed", HostedServiceState.Degraded, error, LogLevel.Error);
                }

                var maximum = Math.Min(_options.WorkerPollInterval.TotalMilliseconds, 250 * (1 << _idleRounds));
                _idleRounds = Math.Min(16, _idleRounds + 1);
                await runtimeState.WaitForWorkAsync(TimeSpan.FromMilliseconds(maximum * (0.8 + Random.Shared.NextDouble() * 0.2)),
                    timeProvider, token);
            }
        }
        finally { _probe.Release(); }
    }

    private async Task<Claim?> TryClaimAsync(CancellationToken token)
    {
        var keys = _owners.Where(owner => !IsSuspended(owner.Key)).Select(owner => owner.Key).ToArray();
        if (keys.Length == 0) return null;
        var ready = await store.GetClaimableOwnersAsync(_options.SchedulerScopeKey, keys, token);
        if (ready.Count == 0) return null;
        for (var visited = 0; visited < _owners.Length; visited++)
        {
            var owner = _owners[_nextOwner];
            _nextOwner = (_nextOwner + 1) % _owners.Length;
            if (!ready.Contains(owner.Key)) continue;
            var admission = owner.Admission.TryEnter();
            if (admission is null) continue;
            try
            {
                if (IsSuspended(owner.Key)) continue;
                var started = timeProvider.GetTimestamp();
                var leases = await store.ClaimAsync(new JobClaimRequest
                {
                    SchedulerScopeKey = _options.SchedulerScopeKey, OwnerKey = owner.Key, LocalJobs = owner.Jobs,
                    JobKeys = owner.Jobs.Keys, HasCapacityHint = true, WorkerInstanceId = _options.WorkerInstanceId,
                    LeaseDuration = _options.ExecutionLeaseDuration
                }, token);
                if (leases.Count == 0) continue;
                var claim = new Claim(leases[0], started, admission);
                admission = null;
                return claim;
            }
            finally { admission?.Dispose(); }
        }
        return null;
    }

    private bool IsSuspended(string owner) => activation?.SuspendedWorkloadOwners.Contains(owner) == true;

    internal Task ExecuteLeaseAsync(JobExecutionLease lease, CancellationToken workerToken,
        long? claimRequestStartedTimestamp = null) =>
        new JobAttemptRunner(store, orchestrator, _options, runtimeState, timeProvider, logger, _metrics)
            .RunAsync(lease, claimRequestStartedTimestamp ?? timeProvider.GetTimestamp(), workerToken, _deadline.Token);

    public Task OnRoleQuarantinedAsync(string roleId, CancellationToken cancellationToken)
    {
        var key = roleHealth?.GetSnapshot().Roles.Single(role => role.RoleId == roleId).WorkloadOwner;
        var owner = _owners.FirstOrDefault(item => item.Key == key);
        return owner?.Admission.CloseAndDrainAsync().WaitAsync(cancellationToken) ?? Task.CompletedTask;
    }

    private sealed record Claim(JobExecutionLease Lease, long Started, RoleWorkAdmission.Lease Admission);
    private sealed record LocalOwner(string Key, Dictionary<string, JobDeclaration> Jobs)
    {
        internal RoleWorkAdmission Admission { get; } = new();
    }
}
