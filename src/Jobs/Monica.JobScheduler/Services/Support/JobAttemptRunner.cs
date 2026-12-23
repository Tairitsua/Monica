using Microsoft.Extensions.Logging;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Metrics;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;
using Monica.Modules;

namespace Monica.JobScheduler.Services.Support;

/// <summary>
/// Supervises one attempt. Cancellation stops business work, loss of ownership stops writes, and only
/// physical exit releases the caller's slot. All deadline comparisons use elapsed time since the request.
/// </summary>
internal sealed class JobAttemptRunner(
    IJobSchedulerStore store, JobOrchestrator orchestrator, ModuleJobSchedulerOption options,
    JobSchedulerRuntimeState runtime, TimeProvider clock, ILogger logger, JobExecutionWorkerMetrics? metrics)
{
    private static readonly Task Never = Task.Delay(Timeout.InfiniteTimeSpan);
    private bool _blocked;

    internal async Task RunAsync(JobExecutionLease lease, long started, CancellationToken stop, CancellationToken deadline)
    {
        try { await SuperviseAsync(lease, started, stop, deadline); }
        finally { if (_blocked) runtime.ChangeBlocked(-1); }
    }

    private async Task SuperviseAsync(JobExecutionLease lease, long started, CancellationToken stop, CancellationToken deadline)
    {
        var grant = new Grant(started, lease.GrantedAtUtc, lease.Execution.LeaseExpiresAtUtc);
        if (stop.IsCancellationRequested || grant.Remaining(clock) <= options.StoreOperationTimeout)
        {
            await SettleAsync(lease, null, deadline);
            return;
        }

        using var business = new CancellationTokenSource();
        using var timers = new CancellationTokenSource();
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stop, timers.Token);
        using var host = CancellationTokenSource.CreateLinkedTokenSource(deadline, timers.Token);
        var timeout = lease.Execution.Template.MaxExecutionTimeout;
        var elapsed = clock.GetTimestamp();
        var timeoutSignal = Task.Delay(timeout, clock, timers.Token);
        var stopSignal = Task.Delay(Timeout.InfiniteTimeSpan, shutdown.Token);
        var hostDeadline = Task.Delay(Timeout.InfiniteTimeSpan, host.Token);
        var renewAt = Delay(options.ExecutionLeaseRenewInterval - clock.GetElapsedTime(started));
        var watchdog = Delay(grant.Remaining(clock));
        var cleanupWarning = Never;
        Task<JobLeaseRenewalResult>? renewal = null;
        var requested = 0L;
        var cancelled = false;
        var timedOut = false;
        var lost = false;
        var callbacks = Task.CompletedTask;
        var execution = Task.Run(() => orchestrator.ExecuteAsync(lease, business.Token));
        try
        {
            while (!execution.IsCompleted || !callbacks.IsCompleted)
            {
                if (deadline.IsCancellationRequested || grant.Remaining(clock) <= TimeSpan.Zero)
                {
                    lost = true;
                    CancelBusiness();
                    Block(lease, "LeaseLost");
                    break;
                }

                if (!business.IsCancellationRequested)
                {
                    if (stop.IsCancellationRequested) CancelBusiness();
                    else if (clock.GetElapsedTime(elapsed) >= timeout)
                    {
                        timedOut = true;
                        CancelBusiness();
                        renewAt = Task.CompletedTask;
                    }
                }
                if (cleanupWarning.IsCompleted)
                {
                    Block(lease, "CancellationOverdue");
                    cleanupWarning = Never;
                }

                if (renewal is { IsCompleted: true })
                {
                    JobLeaseRenewalResult? result = null;
                    try { result = await renewal; }
                    catch (Exception error) { logger.LogWarning(error, "Renewal failed for {Id}", lease.Execution.InstanceId); }
                    var late = clock.GetElapsedTime(requested) >= options.StoreOperationTimeout;
                    renewal = null;
                    if (result?.Status == JobLeaseRenewalStatus.Lost || grant.Remaining(clock) <= TimeSpan.Zero)
                    {
                        lost = true;
                        CancelBusiness();
                        Block(lease, "LeaseLost");
                        break;
                    }
                    if (late || result is null)
                    {
                        renewAt = Delay(TimeSpan.FromMilliseconds(250));
                        continue;
                    }

                    grant = new Grant(requested, result.GrantedAtUtc!.Value, result.LeaseExpiresAtUtc);
                    watchdog = Delay(grant.Remaining(clock));
                    // A timeout observed while this renewal was in flight needs an immediate follow-up grant.
                    if (!renewAt.IsCompleted)
                        renewAt = Delay(options.ExecutionLeaseRenewInterval - clock.GetElapsedTime(requested));
                    if (result.Status == JobLeaseRenewalStatus.CancellationRequested)
                    {
                        cancelled = true;
                        CancelBusiness();
                    }
                    continue;
                }

                if (renewal is null && renewAt.IsCompleted)
                {
                    requested = clock.GetTimestamp();
                    var observed = timedOut;
                    var remaining = grant.Remaining(clock);
                    var budget = remaining < options.StoreOperationTimeout ? remaining : options.StoreOperationTimeout;
                    renewal = RunProviderAsync(lease, budget, deadline, finalizing: false,
                        token => store.RenewLeaseAsync(lease.LeaseKey, options.ExecutionLeaseDuration, token, observed));
                    renewAt = Never;
                    continue;
                }

                await Task.WhenAny(execution.IsCompleted ? callbacks : execution,
                    business.IsCancellationRequested ? Never : timeoutSignal, business.IsCancellationRequested ? Never : stopSignal,
                    hostDeadline, cleanupWarning, watchdog, renewal ?? renewAt);
            }

            var resultTask = await execution;
            try { await callbacks; }
            catch (Exception error) { logger.LogError(error, "Cancellation callback failed for {Id}", lease.Execution.InstanceId); }
            if (lost || deadline.IsCancellationRequested || grant.Remaining(clock) <= TimeSpan.Zero) return;
            timedOut |= !business.IsCancellationRequested && clock.GetElapsedTime(elapsed) >= timeout;
            var release = stop.IsCancellationRequested && !timedOut && !cancelled && resultTask.Outcome == JobAttemptOutcome.Cancelled;
            await SettleAsync(lease, release ? null : new JobAttemptCompletion
            {
                LeaseKey = lease.LeaseKey,
                Outcome = cancelled ? JobAttemptOutcome.Cancelled : timedOut ? JobAttemptOutcome.Failed : resultTask.Outcome,
                Message = timedOut ? $"Execution timed out after {timeout}" : resultTask.Message,
                RetryDelay = options.ExecutionRetryDelay
            }, deadline);
        }
        finally
        {
            await timers.CancelAsync();
            if (renewal is not null)
            {
                // Settlement is fenced independently. Do not cancel a successful renewal just because work ended.
                if (!renewal.IsCompleted && await Task.WhenAny(renewal, DelayRemaining()) != renewal)
                    Block(lease, "RenewalDrain");
                try { await renewal; }
                catch (Exception error) { logger.LogDebug(error, "Renewal exited for {Id}", lease.Execution.InstanceId); }
            }
        }

        void CancelBusiness()
        {
            if (business.IsCancellationRequested) return;
            callbacks = business.CancelAsync();
            cleanupWarning = Delay(options.ExecutionLeaseDuration);
        }

        Task Delay(TimeSpan duration) => duration <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(duration, clock, timers.Token);
        Task DelayRemaining() => Task.Delay(TimeSpan.FromTicks(Math.Max(0,
            (options.StoreOperationTimeout - clock.GetElapsedTime(requested)).Ticks)), clock, deadline);
    }

    private async Task SettleAsync(JobExecutionLease lease, JobAttemptCompletion? outcome, CancellationToken deadline)
    {
        if (deadline.IsCancellationRequested) return;
        try
        {
            var result = await RunProviderAsync(lease, options.ExecutionFinalizationTimeout, deadline, finalizing: true,
                token => outcome is null ? store.ReleaseLeaseAsync(lease.LeaseKey, token) : store.CompleteAttemptAsync(outcome, token));
            if (result.Status == JobAttemptCompletionStatus.Lost)
                logger.LogWarning("Discarded stale outcome for {Id}", lease.Execution.InstanceId);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Finalization outcome unknown for {Id}. Recovery will inspect durable state.", lease.Execution.InstanceId);
        }
    }

    // The timer owns only the I/O cancellation signal. The provider task and its callbacks both
    // belong to this slot, even when the business task has already entered finalization.
    private async Task<T> RunProviderAsync<T>(JobExecutionLease lease, TimeSpan budget, CancellationToken deadline,
        bool finalizing, Func<CancellationToken, Task<T>> action)
    {
        if (budget <= TimeSpan.Zero || deadline.IsCancellationRequested) throw new OperationCanceledException(deadline);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        using var provider = new CancellationTokenSource();
        var timeout = Task.Delay(budget, clock, timer.Token);
        var operation = Task.Run(() => action(provider.Token));
        try
        {
            if (await Task.WhenAny(operation, timeout) != operation)
            {
                if (finalizing) Block(lease, "FinalizationDeadline");
                else metrics?.Record("RenewalDeadline");
                try { await provider.CancelAsync(); }
                catch (Exception error) { logger.LogWarning(error, "Provider cancellation failed for {Id}", lease.Execution.InstanceId); }
            }
            return await operation;
        }
        finally { await timer.CancelAsync(); }
    }

    private void Block(JobExecutionLease lease, string reason)
    {
        if (_blocked) return;
        _blocked = true;
        runtime.ChangeBlocked(1);
        metrics?.Record(reason);
        logger.LogWarning("Execution {InstanceId} still occupies its slot after {Reason}", lease.Execution.InstanceId, reason);
    }

    private readonly record struct Grant(long Requested, DateTimeOffset Granted, DateTimeOffset? Expires)
    {
        public TimeSpan Remaining(TimeProvider clock) =>
            (Expires ?? Granted) - Granted - TimeSpan.FromSeconds(2) - clock.GetElapsedTime(Requested);
    }
}
