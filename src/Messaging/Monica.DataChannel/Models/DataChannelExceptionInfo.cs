using Monica.Core.ObservableInstance.Models;

namespace Monica.DataChannel.Models;

/// <summary>One registration's exception evidence in descending sequence order. Counts cover the entire retained
/// window, even when the request selects a smaller subset.</summary>
public sealed class DataChannelExceptionInfo
{
    /// <summary>UTC time of the read.</summary>
    public DateTime CapturedAt { get; init; } = DateTime.UtcNow;
    /// <summary>Maximum requested number of records. Nonpositive limits produce an empty subset.</summary>
    public int RequestedCount { get; init; }
    /// <summary>Host-local channel key.</summary>
    public required string ChannelId { get; init; }
    /// <summary>Identity of the currently materialized registration.</summary>
    public required string RegistrationId { get; init; }
    /// <summary>Null when local retention is disabled. Entries are omitted from this summary.</summary>
    public ExceptionWindow? Summary { get; init; }
    /// <summary>Number of retained exceptions.</summary>
    public int CurrentExceptions => Summary?.Retained ?? 0;
    /// <summary>Observed exception events, including cleared and evicted records.</summary>
    public long TotalExceptions => Summary?.Total ?? 0;
    /// <summary>Retention capacity for this registration.</summary>
    public int MaxPoolSize => Summary?.Capacity ?? 0;
    /// <summary>Requested subset of retained records, newest first.</summary>
    public List<ExceptionEvidence> Exceptions { get; init; } = [];
}
