using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.Abstractions;

/// <summary>Enqueues local triggered jobs. Supply a stable instance ID for idempotent immediate enqueue.</summary>
public interface IJobManager
{
    /// <summary>Enqueues a parameterless job. A relative delay is incompatible with a reusable instance ID.</summary>
    Task<string> EnqueueAsync<TJob>(TimeSpan? delay = null, CancellationToken cancellationToken = default,
        string? instanceId = null) where TJob : IJob;

    /// <summary>Enqueues a job with its typed payload. Replays must use the same job and payload.</summary>
    Task<string> EnqueueAsync<TJob, TArgs>(TArgs args, TimeSpan? delay = null,
        CancellationToken cancellationToken = default, string? instanceId = null)
        where TJob : IJob<TArgs> where TArgs : class;

    /// <summary>Requests cooperative cancellation of a queued or running execution.</summary>
    Task<JobCancellationResult> CancelExecutionAsync(string instanceId, CancellationToken cancellationToken = default);
}
