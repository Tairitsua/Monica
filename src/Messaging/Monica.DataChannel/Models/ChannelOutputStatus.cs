namespace Monica.DataChannel.Models;

/// <summary>Detached, endpoint-local business writes since initialization. Excludes heartbeats and middleware rejections.</summary>
public sealed record ChannelOutputStatus
{
    /// <summary>Whether the provider has a live target, when known. This does not prove progress.</summary>
    public bool? IsAvailable { get; init; }
    /// <summary>UTC time of the last endpoint dispatch.</summary>
    public DateTimeOffset? LastAttemptAt { get; init; }
    /// <summary>UTC time of the last completed target write.</summary>
    public DateTimeOffset? LastCompletedAt { get; init; }
    /// <summary>UTC time of the last unsuccessful attempt, including cancellation.</summary>
    public DateTimeOffset? LastFailureAt { get; init; }
    /// <summary>Most recent settled attempt, or null before the first settlement.</summary>
    public ChannelWriteState? LastState { get; init; }
    /// <summary>Type of the last transport error. Full exceptions use the authorized exception ledger.</summary>
    public string? LastError { get; init; }
    /// <summary>Attempts that completed the provider contract, including sends followed by cleanup errors.</summary>
    public long CompletedCount { get; init; }
    /// <summary>Attempts that did not complete, including indeterminate writes.</summary>
    public long FailedCount { get; init; }
    /// <summary>Subset of unsuccessful attempts which may already have had effects.</summary>
    public long IndeterminateCount { get; init; }
    /// <summary>Successive failures. Cancellation before I/O does not affect transport health.</summary>
    public long ConsecutiveFailures { get; init; }
    /// <summary>Endpoint calls still preparing or waiting to write.</summary>
    public int PendingWrites { get; init; }
    /// <summary>Calls that have reached the transport write boundary.</summary>
    public int ActiveWrites { get; init; }
    /// <summary>Elapsed wait of the oldest pending attempt, or null when none are pending.</summary>
    public TimeSpan? OldestPendingDuration { get; init; }
    /// <summary>Elapsed time since the oldest active attempt started I/O, or null when none are active.</summary>
    public TimeSpan? OldestActiveWriteDuration { get; init; }
}
