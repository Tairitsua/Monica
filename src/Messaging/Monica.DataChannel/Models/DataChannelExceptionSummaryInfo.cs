using Monica.Core.ObservableInstance.Models;

namespace Monica.DataChannel.Models;

/// <summary>
/// Aggregated exception statistics for the data channel layer.
/// </summary>
public class DataChannelExceptionSummaryInfo
{
    /// <summary>Gets or sets the UTC start time of the aggregate read.</summary>
    public DateTime CapturedAt { get; set; }
    /// <summary>
    /// Total number of registered channels.
    /// </summary>
    public int TotalChannels { get; set; }
    
    /// <summary>
    /// Channels whose captured history retains exception records.
    /// </summary>
    public int ChannelsWithExceptions { get; set; }
    
    /// <summary>
    /// Sum of retained exception counts across the captured channels.
    /// </summary>
    public long TotalCurrentExceptions { get; set; }

    /// <summary>
    /// Accumulated number of exception events recorded historically.
    /// </summary>
    public long TotalHistoricalExceptions { get; set; }
    
    /// <summary>
    /// Detailed statistics per channel.
    /// </summary>
    public List<DataChannelExceptionSummaryItem> ChannelSummaries { get; set; } = new();
}

/// <summary>
/// Per-channel exception statistics.
/// </summary>
public class DataChannelExceptionSummaryItem
{
    /// <summary>UTC time of the channel capture.</summary>
    public DateTime CapturedAt { get; init; }
    /// <summary>Optional channel group.</summary>
    public string? GroupId { get; init; }
    /// <summary>Host-local channel key.</summary>
    public required string ChannelId { get; init; }
    /// <summary>Identity of this materialized pipeline.</summary>
    public required string RegistrationId { get; init; }
    /// <summary>Observed exception counters without retained entries. Null when local retention is disabled.</summary>
    public ExceptionWindow? Summary { get; init; }
    /// <summary>Number of retained exception events.</summary>
    public int CurrentExceptionCount => Summary?.Retained ?? 0;
    /// <summary>Number of observed events during known coverage for this registration.</summary>
    public long TotalExceptionCount => Summary?.Total ?? 0;
    /// <summary>Whether any exception events are currently retained.</summary>
    public bool HasExceptions => CurrentExceptionCount > 0;
    /// <summary>UTC timestamp of the latest retained event, or null after clearing.</summary>
    public DateTime? LatestException => HasExceptions ? Summary?.LastAt : null;
}
