namespace Monica.StateStore.TaskProgress;

/// <summary>Starts single-writer executions and reads their most recently published snapshots.</summary>
public interface ITaskProgressService
{
    /// <summary>
    /// Publishes the initial snapshot and returns its sole writer. Dispose it with <c>await using</c>.
    /// Supply a fresh ID only when observers need it before this call returns. Never reuse an expired ID.
    /// The token controls creation only. The caller owns cancellation of the work.
    /// </summary>
    /// <exception cref="InvalidOperationException">A snapshot already exists for this ID.</exception>
    Task<ProgressRun> StartAsync(Guid? runId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the last published snapshot. A missing or expired snapshot returns <see langword="null"/>.
    /// Storage failures propagate. Reading never acquires ownership or extends retention.
    /// </summary>
    Task<ProgressSnapshot?> GetAsync(Guid runId, CancellationToken cancellationToken = default);
}
