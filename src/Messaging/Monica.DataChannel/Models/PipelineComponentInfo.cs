using Monica.Core.Diagnostics;
using System.Collections.ObjectModel;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Abstractions.Pipeline;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Models;

/// <summary>Detached component identity and evidence, with optional values and no live component references.</summary>
public class PipelineComponentInfo
{
    /// <summary>Captures standalone evidence without an owner-issued action key or stage ordinal.</summary>
    /// <param name="component">The component whose values are read immediately.</param>
    public PipelineComponentInfo(IPipelineComponent component)
        : this(component, component is IPipelineEndpoint endpoint
            ? endpoint.EntranceType == ChannelSide.Inner ? PipelineComponentStage.InnerEndpoint : PipelineComponentStage.OuterEndpoint
            : component is IPipelineEndpointMiddleware ? PipelineComponentStage.EndpointConfiguration : PipelineComponentStage.Transform,
            -1, string.Empty)
    {
    }

    internal PipelineComponentInfo(PipelineComponentRegistration registration, Type? declaration, bool includeDetails)
        : this(registration.Component, registration.Stage, registration.Ordinal, registration.Key, declaration, includeDetails)
    {
    }

    private PipelineComponentInfo(IPipelineComponent component, PipelineComponentStage stage, int ordinal, string componentKey, Type? declaration = null, bool includeDetails = true)
    {
        var componentType = declaration ?? (component is TransientComponentProxyBase proxy ? proxy.DeclaredComponentType : component.GetType());
        Type = component is IPipelineEndpoint ? PipelineComponentKind.Endpoint : GetPipeComponentType(componentType);
        Stage = stage;
        Ordinal = ordinal;
        ComponentKey = componentKey;
        CapturedAt = DateTime.UtcNow;
        Name = componentType.GetCleanName();
        TypeName = componentType.GetCleanFullName();
        AssemblyQualifiedName = componentType.AssemblyQualifiedName ?? TypeName;
        IsTransient = component is TransientComponentProxyBase;
        CanDebugMessages = component is MessageDebuggerMiddleware && !IsTransient;
        IsDebuggerActive = component is MessageDebuggerMiddleware { IsActive: true } && CanDebugMessages;
        // A transient declaration is inspectable without resolving a scoped receiver or middleware.
        if (includeDetails)
            Metadata = DataChannelValueSnapshot.Capture(() => component is TransientComponentProxyBase transient
                ? transient.DeclaredMetadata : (object?)component.GetMetadata());
        if (component is IPipelineEndpoint)
        {
            if (component is Providers.TCP.TcpClientEndpoint client) ConnectionEpoch = client.CurrentEpoch;
            if (component is Providers.TCP.TcpServerEndpoint server) LastBroadcastFailure = server.LastBroadcastFailure;
            if (component is IDataChannelEndpointStatusSource source)
            {
                var status = source.GetStatus();
                EndpointDirection = status.Direction;
                InputStatus = status.InputStatus;
                Transport = status.Transport;
            }
            else if (component is CommunicationEndpointBase endpoint) EndpointDirection = endpoint.ConfiguredDirection;
            else if (component is TransientComponentProxyBase { DeclaredMetadata: CommunicationOptions options })
                EndpointDirection = options.Direction;
        }
        if (includeDetails && component is PipelineInfoDisplayMiddlewareBase infoMiddleware)
        {
            InfoDictionary = new ReadOnlyDictionary<string, DataChannelValueSnapshot>(infoMiddleware.GetInfoDictionary()
                .ToDictionary(entry => entry.Key, entry => DataChannelValueSnapshot.Capture(entry.Value), StringComparer.Ordinal));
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
        MaxMessages = (step.Options as CaptureOptions)?.MaxMessages;
        Ordinal = index;
        ComponentKey = key;
        CapturedAt = DateTime.UtcNow;
        Name = step.ComponentType.GetCleanName();
        TypeName = step.ComponentType.GetCleanFullName();
        AssemblyQualifiedName = step.ComponentType.AssemblyQualifiedName ?? TypeName;
        IsTransient = true;
        CanDebugMessages = step.Options is CaptureOptions && step.ComponentType.IsGenericType &&
            step.ComponentType.GetGenericTypeDefinition() == typeof(MessageDebugger<>);
        IsDebuggerActive = state is MessageDebuggerMiddleware { IsActive: true };
        if (!includeDetails) return;
        Metadata = DataChannelValueSnapshot.Capture(new { Input = step.Input.GetCleanFullName(), Output = step.Output.GetCleanFullName() });
        if (state is PipelineInfoDisplayMiddlewareBase info)
            InfoDictionary = new ReadOnlyDictionary<string, DataChannelValueSnapshot>(info.GetInfoDictionary()
                .ToDictionary(entry => entry.Key, entry => DataChannelValueSnapshot.Capture(entry.Value), StringComparer.Ordinal));
    }

    /// <summary>Stable one-based registration address within the declared direction.</summary>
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

    /// <summary>Execution direction of a typed step. Legacy shared transforms have no assigned direction.</summary>
    public ChannelFlow? Direction { get; }

    /// <summary>Gets the classification of the declared CLR type, independent of stage membership.</summary>
    public PipelineComponentKind Type { get; }
    /// <summary>Gets the component's actual registration stage.</summary>
    public PipelineComponentStage Stage { get; }
    /// <summary>Gets the zero-based index within the stage, or -1 for a standalone capture.</summary>
    public int Ordinal { get; }
    /// <summary>Gets the opaque channel-local registration key, or empty for a standalone capture.</summary>
    public string ComponentKey { get; }
    /// <summary>Gets the UTC time when component evidence capture began.</summary>
    public DateTime CapturedAt { get; }
    /// <summary>Gets the declared concrete CLR type's normalized display name.</summary>
    public string Name { get; }
    /// <summary>Gets the declared concrete CLR type's normalized full display name.</summary>
    public string TypeName { get; }
    /// <summary>Gets the declared concrete CLR type's assembly-qualified identity.</summary>
    public string AssemblyQualifiedName { get; }
    /// <summary>Gets whether the component resolves fresh scoped instances for each operation.</summary>
    public bool IsTransient { get; }
    /// <summary>Gets whether this registration owns a persistent debugger queue, including derived debuggers.</summary>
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
    /// <summary>Gets detached information values for persistent information-display middleware, if present.</summary>
    public IReadOnlyDictionary<string, DataChannelValueSnapshot>? InfoDictionary { get; }

    /// <summary>Classifies the supplied declared concrete component type.</summary>
    /// <param name="type">The CLR type to classify.</param>
    /// <returns>The matching component kind, independent of processing stage.</returns>
    public static PipelineComponentKind GetPipeComponentType(Type type)
    {
        if (type.IsAssignableTo(typeof(IPipelineEndpoint))) return PipelineComponentKind.Endpoint;
        if (type.IsAssignableTo(typeof(PipelineInfoDisplayMiddlewareBase))) return PipelineComponentKind.InfoDisplayMiddleware;
        if (type.IsAssignableTo(typeof(IPipelineMonitorMiddleware))) return PipelineComponentKind.MonitorMiddleware;
        if (type.IsAssignableTo(typeof(IPipelineTransformMiddleware))) return PipelineComponentKind.TransformMiddleware;
        if (type.IsAssignableTo(typeof(IPipelineEndpointMiddleware))) return PipelineComponentKind.EndpointMiddleware;
        return PipelineComponentKind.BaseMiddleware;
    }
}
