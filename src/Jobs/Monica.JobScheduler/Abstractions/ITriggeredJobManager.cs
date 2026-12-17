namespace Monica.JobScheduler.Abstractions;

/// <summary>Queues and cancels durable executions of locally registered triggered jobs.</summary>
public interface ITriggeredJobManager
{
    /// <summary>Enqueues an execution for the local job registered with <typeparamref name="TArgs"/>.</summary>
    /// <typeparam name="TArgs">The registered argument contract used to select the job.</typeparam>
    /// <param name="args">The payload serialized into the durable queue.</param>
    /// <param name="delay">Minimum wait before execution becomes eligible. Null means immediate eligibility.</param>
    /// <param name="cancellationToken">Cancels the enqueue operation.</param>
    /// <returns>The execution instance ID accepted by <see cref="CancelExecutionAsync"/>.</returns>
    Task<string> EnqueueAsync<TArgs>(
        TArgs args,
        TimeSpan? delay = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels a queued execution immediately or requests cooperative cancellation from a running execution.
    /// </summary>
    /// <param name="instanceId">The instance ID returned from EnqueueAsync.</param>
    /// <param name="cancellationToken">Cancellation token for the durable store operation.</param>
    /// <returns>The durable cancellation outcome.</returns>
    Task<Models.Execution.JobCancellationResult> CancelExecutionAsync(
        string instanceId,
        CancellationToken cancellationToken = default);
}
