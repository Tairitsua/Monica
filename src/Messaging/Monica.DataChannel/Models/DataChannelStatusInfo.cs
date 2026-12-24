using Monica.Core.ObservableInstance.Models;

namespace Monica.DataChannel.Models;

/// <summary>
/// Status snapshot of a DataChannel for the UI layer.
/// </summary>
public class DataChannelStatusInfo
{
    /// <summary>
    /// Channel ID
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Identity of the materialized typed channel generation, when present.</summary>
    public Guid? Generation { get; init; }
    /// <summary>Effective source and destination on the local side.</summary>
    public ChannelEndpointContract? LocalContract { get; init; }
    /// <summary>Effective source and destination on the peer side.</summary>
    public ChannelEndpointContract? PeerContract { get; init; }

    /// <summary>Enabled directions of a typed declaration. Legacy pipelines derive direction from provider configuration.</summary>
    public ChannelFlow? Flow { get; init; }
    /// <summary>Gets or sets the exact pipeline group ID; null or empty indicates ungrouped.</summary>
    public string? GroupId { get; set; }

    /// <summary>Gets or sets the UTC time of this channel capture.</summary>
    public DateTime CapturedAt { get; set; }

    /// <summary>Registration identity. Supply this value when reading details or clearing retained evidence.</summary>
    public required string RegistrationId { get; init; }
    /// <summary>UTC creation time of this registration.</summary>
    public DateTime RegisteredAt { get; init; }
    /// <summary>Accepted attempts from the peer, including completed receiver calls.</summary>
    public required ChannelDeliveryProgress Inbound { get; init; }
    /// <summary>Accepted attempts from the local side, independent of transport confirmation.</summary>
    public required ChannelDeliveryProgress Outbound { get; init; }
    /// <summary>Null when local exception retention is disabled. Entries are excluded from status reads.</summary>
    public ExceptionWindow? Exceptions { get; init; }
    /// <summary>Local exception capacity for this registration.</summary>
    public int MaxHistorySize => Exceptions?.Capacity ?? 0;

    /// <summary>
    /// Detached captures of the configured middleware registrations.
    /// </summary>
    public List<PipelineComponentInfo> Middlewares { get; set; } = new();
    
    /// <summary>
    /// Representation of the pipeline's inner endpoint.
    /// </summary>
    public PipelineComponentInfo InnerEndpoint { get; set; } = null!;
    
    /// <summary>
    /// Representation of the pipeline's outer endpoint.
    /// </summary>
    public PipelineComponentInfo OuterEndpoint { get; set; } = null!;
    
    /// <summary>
    /// Flag indicating whether the channel is currently unavailable.
    /// </summary>
    public bool IsNotAvailable { get; set; }
    
    /// <summary>
    /// Indicates whether the channel has finished initialization.
    /// </summary>
    public bool IsInitialized { get; set; }
    
    /// <summary>
    /// Indicates whether the channel is currently initializing.
    /// </summary>
    public bool IsInitializing { get; set; }

    /// <summary>Safe reason for an initialization or cleanup failure, independent of exception retention.</summary>
    public string? InitializationError { get; set; }
    
    /// <summary>
    /// Indicates whether the captured history retains any exception records.
    /// </summary>
    public bool HasExceptions => ExceptionCount > 0;
    
    /// <summary>
    /// Number of retained exception records; this is not an active failure count.
    /// </summary>
    public int ExceptionCount => Exceptions?.Retained ?? 0;
    
    /// <summary>
    /// Cumulative exception count for the channel.
    /// </summary>
    public long TotalExceptionCount => Exceptions?.Total ?? 0;
}
