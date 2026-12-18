namespace Monica.StateStore.TaskProgress;

/// <summary>A complete observation. Each report replaces all fields of the preceding update.</summary>
/// <param name="Completed">Absolute amount processed in the current phase, if known.</param>
/// <param name="Total">Total amount in the same units. A missing or zero total has no percentage.</param>
/// <param name="Phase">Optional name of the current phase.</param>
/// <param name="Message">Optional detail for observers.</param>
public readonly record struct ProgressUpdate(
    long? Completed = null, long? Total = null, string? Phase = null, string? Message = null);

/// <summary>The execution owner's final assessment, independent of the amount processed.</summary>
public enum ProgressOutcome
{
    /// <summary>The tracked operation succeeded.</summary>
    Succeeded,
    /// <summary>The tracked operation failed.</summary>
    Failed,
    /// <summary>The work stopped in response to cancellation.</summary>
    Cancelled,
    /// <summary>The owner left the scope without declaring a result.</summary>
    Interrupted
}

/// <summary>An immutable observation of one execution. The store retains only the latest publication.</summary>
/// <param name="RunId">Unique ID for this attempt.</param>
/// <param name="Revision">Increasing within this attempt. Coalescing can skip numbers.</param>
/// <param name="StartedAt">UTC time of creation.</param>
/// <param name="UpdatedAt">UTC time of the observation, independent of storage and retrieval times.</param>
/// <param name="Update">Most recent counters, phase and message.</param>
/// <param name="Outcome">Null while running at the time of observation, even when all units are processed.</param>
public sealed record ProgressSnapshot(
    Guid RunId, long Revision, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt,
    ProgressUpdate Update, ProgressOutcome? Outcome);
