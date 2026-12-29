using Monica.Core.Diagnostics;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Models;

/// <summary>Detached component identity and evidence, with optional values and no live component references.</summary>
public class PipelineComponentInfo
{
    internal PipelineComponentInfo(CommunicationEndpointBase? endpoint, IChannelEndpointOptions options,
        bool local, string instanceId, bool includeDetails)
    {
        var componentType = endpoint?.GetType() ?? (options as ApplicationEndpointOptions)?.Receiver ?? options.GetType();
        Type = PipelineComponentKind.Endpoint;
        Stage = local ? PipelineComponentStage.LocalEndpoint : PipelineComponentStage.PeerEndpoint;
        ComponentKey = $"{instanceId}/{Stage}";
        CapturedAt = DateTime.UtcNow;
        Name = componentType.GetCleanName();
        TypeName = componentType.GetCleanFullName();
        AssemblyQualifiedName = componentType.AssemblyQualifiedName ?? TypeName;
        if (endpoint is Providers.TCP.TcpClientEndpoint client) ConnectionEpoch = client.CurrentEpoch;
        if (endpoint is Providers.TCP.TcpServerEndpoint server) LastBroadcastFailure = server.LastBroadcastFailure;
        if (endpoint is IDataChannelEndpointStatusSource source)
        {
            var status = source.GetStatus();
            if (includeDetails) Metadata = DataChannelValueSnapshot.Capture(status);
            EndpointDirection = status.Direction;
            InputStatus = status.InputStatus;
            Transport = status.Transport;
        }
        else if (options is TransportOptions metadata)
        {
            EndpointDirection = metadata.Direction;
            if (includeDetails) Metadata = DataChannelValueSnapshot.Capture(metadata);
        }
    }

    internal PipelineComponentInfo(ChannelStep step, ChannelFlow direction, int index, string key, ChannelStageState? stageState, bool includeDetails)
    {
        Type = PipelineComponentKind.TransformMiddleware;
        Stage = PipelineComponentStage.Transform;
        Direction = direction;
        SlotKey = $"{(direction == ChannelFlow.PeerToLocal ? "to-local" : "to-peer")}#{index + 1}";
        var state = stageState?.Value;
        InputType = step.Input.GetCleanName();
        OutputType = step.Output.GetCleanName();
        IsFilter = step.IsFilter;
        FilteredMessages = step.IsFilter ? stageState?.Filtered : null;
        if (includeDetails && step.Options is { } options)
        {
            var snapshot = DataChannelValueSnapshot.Capture(options.GetDiagnostics);
            RegisteredOptions = snapshot with { TypeName = options.GetType().GetCleanName() };
        }
        MaxMessages = step.CaptureCapacity;
        Ordinal = index;
        ComponentKey = key;
        CapturedAt = DateTime.UtcNow;
        Name = step.ComponentType.GetCleanName();
        TypeName = step.ComponentType.GetCleanFullName();
        AssemblyQualifiedName = step.ComponentType.AssemblyQualifiedName ?? TypeName;
        CanDebugMessages = MaxMessages.HasValue;
        IsDebuggerActive = state is MessageCapture { IsActive: true };
        if (!includeDetails) return;
        Metadata = DataChannelValueSnapshot.Capture(new { Input = step.Input.GetCleanFullName(), Output = step.Output.GetCleanFullName() });
    }

    /// <summary>Stable direction and ordinal used in links to a middleware step.</summary>
    public string? SlotKey { get; }
    /// <summary>Declared type accepted by this middleware.</summary>
    public string? InputType { get; }
    /// <summary>Declared type produced by this middleware.</summary>
    public string? OutputType { get; }
    /// <summary>Operator-safe projection supplied by the registered options.</summary>
    public DataChannelValueSnapshot? RegisteredOptions { get; }
    /// <summary>Whether this registration can deliberately filter an inbound record.</summary>
    public bool IsFilter { get; }
    /// <summary>Filter decisions at this stage in the observed generation, before source acknowledgement.</summary>
    public long? FilteredMessages { get; }
    /// <summary>Configured maximum number of samples at this capture point.</summary>
    public int? MaxMessages { get; }

    /// <summary>Delivery direction for middleware, or null for an endpoint.</summary>
    public ChannelFlow? Direction { get; }

    /// <summary>Gets the classification of the declared CLR type, independent of stage membership.</summary>
    public PipelineComponentKind Type { get; }
    /// <summary>Gets the component's actual registration stage.</summary>
    public PipelineComponentStage Stage { get; }
    /// <summary>Gets the zero-based index within the direction, or zero for an endpoint.</summary>
    public int Ordinal { get; }
    /// <summary>Gets the opaque key for this registration or generation-scoped step.</summary>
    public string ComponentKey { get; }
    /// <summary>Gets the UTC time when component evidence capture began.</summary>
    public DateTime CapturedAt { get; }
    /// <summary>Gets the declared concrete CLR type's normalized display name.</summary>
    public string Name { get; }
    /// <summary>Gets the declared concrete CLR type's normalized full display name.</summary>
    public string TypeName { get; }
    /// <summary>Gets the declared concrete CLR type's assembly-qualified identity.</summary>
    public string AssemblyQualifiedName { get; }
    /// <summary>Gets whether this registration owns a capture queue in the current generation.</summary>
    public bool CanDebugMessages { get; }
    /// <summary>Gets whether the persistent debugger was capturing when this component was read.</summary>
    public bool IsDebuggerActive { get; }
    /// <summary>Gets the configured direction when the endpoint exposes typed communication options.</summary>
    /// <remarks>Null represents unknown direction. It is independent of the transport's supported directions.</remarks>
    public ConnectionDirection? EndpointDirection { get; }
    /// <summary>Detached component metadata on detail reads. Summary reads leave all values empty.</summary>
    public DataChannelValueSnapshot Metadata { get; } = EmptyMetadata;
    private static readonly DataChannelValueSnapshot EmptyMetadata = new(null, null, null);
    /// <summary>Optional detached partitioned input status for an operator view.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PartitionedInputStatus? InputStatus { get; }
    /// <summary>Live output evidence captured for the enabled transport destination, otherwise null.</summary>
    public ChannelOutputStatus? OutputStatus { get; internal init; }
    /// <summary>Opaque identifier of the currently connected TCP client socket, when present.</summary>
    public Guid? ConnectionEpoch { get; }
    /// <summary>Last failed TCP fan-out for a server endpoint, independent of later successful sends.</summary>
    public Providers.TCP.TcpBroadcastFailure? LastBroadcastFailure { get; }
    /// <summary>Provider-supplied routing identity without credentials or a live client.</summary>
    public EndpointTransportInfo? Transport { get; }
}
