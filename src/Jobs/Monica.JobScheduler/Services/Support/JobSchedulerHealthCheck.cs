using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Monica.JobScheduler.Services.Support;

/// <summary>
/// Reports whether the local scheduling and execution responsibilities have reached a usable state.
/// </summary>
internal sealed class JobSchedulerHealthCheck(JobSchedulerRuntimeState runtimeState) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (runtimeState.WorkerCapacity > 0 && runtimeState.BlockedSlots >= runtimeState.WorkerCapacity)
            return Task.FromResult(HealthCheckResult.Unhealthy("All worker slots are waiting for overdue cleanup."));
        if (runtimeState.SchedulingReady && runtimeState.WorkerReady)
        {
            var warning = runtimeState.OwnerWarning ?? runtimeState.CleanupWarning;
            if (runtimeState.BlockedSlots > 0)
                warning = $"{runtimeState.BlockedSlots} worker slot(s) are waiting for overdue cleanup.";
            return Task.FromResult(warning is null
                ? HealthCheckResult.Healthy("JobScheduler scheduling and execution responsibilities are ready.")
                : HealthCheckResult.Degraded(warning));
        }

        var reasons = new[]
            {
                runtimeState.SchedulingReady ? null : runtimeState.SchedulingMessage ?? "Scheduling has not initialized.",
                runtimeState.WorkerReady ? null : runtimeState.WorkerMessage ?? "Worker has not initialized."
            }
            .Where(static reason => reason is not null);
        return Task.FromResult(HealthCheckResult.Unhealthy(string.Join(" ", reasons)));
    }
}
