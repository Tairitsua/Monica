using Monica.DataChannel.Abstractions.Communication;

namespace Monica.DataChannel;

/// <summary>Declares both endpoints and the processing order for each enabled direction.</summary>
public sealed class ChannelOptions
{
    /// <summary>Unique host-local channel identity.</summary>
    public required string Id { get; init; }
    /// <summary>Optional operational group.</summary>
    public string? GroupId { get; init; }
    /// <summary>Local application or transport endpoint.</summary>
    public required IChannelEndpointOptions Local { get; init; }
    /// <summary>Peer transport endpoint.</summary>
    public required IChannelEndpointOptions Peer { get; init; }
    /// <summary>Determines which transport resources and delivery chains are enabled.</summary>
    public required ChannelFlow Flow { get; init; }
    /// <summary>Time allowed for in-flight deliveries and source acknowledgements before cancellation. Defaults to 30 seconds.</summary>
    public TimeSpan DrainTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Steps executed in declaration order for messages from the peer.</summary>
    public IReadOnlyList<Middleware> ToLocalMiddleware { get; init; } = [];
    /// <summary>Steps executed in declaration order for messages sent to the peer.</summary>
    public IReadOnlyList<Middleware> ToPeerMiddleware { get; init; } = [];
}

/// <summary>Directions enabled for a channel. Application writes originate at Local.</summary>
public enum ChannelFlow { PeerToLocal = 1, LocalToPeer, Duplex }

/// <summary>Declares the message produced and accepted by an endpoint. A missing type disables that capability.</summary>
public interface IChannelEndpointOptions
{
    /// <summary>Message emitted into the pipeline.</summary>
    Type? SourceType { get; }
    /// <summary>Message accepted from the pipeline.</summary>
    Type? DestinationType { get; }
}

/// <summary>Base for provider options with explicit wire contracts. Existing builder callers retain their configured direction.</summary>
public abstract class TransportOptions<TEndpoint, TRead, TWrite> : CommunicationOptions<TEndpoint>, IChannelEndpointOptions
    where TEndpoint : CommunicationEndpointBase
{
    /// <summary>Actual type emitted by this configuration.</summary>
    protected virtual Type ReadType => typeof(TRead);
    Type IChannelEndpointOptions.SourceType => ReadType;
    Type IChannelEndpointOptions.DestinationType => typeof(TWrite);
}

/// <summary>Application endpoint configuration. The receiver is created in the delivery scope.</summary>
public abstract class ApplicationEndpointOptions : IChannelEndpointOptions
{
    internal ApplicationEndpointOptions(Type? receiver, Type? writer) => (Receiver, SourceType) = (receiver, writer);
    internal Type? Receiver { get; }
    /// <inheritdoc />
    public Type? SourceType { get; }
    /// <inheritdoc />
    public Type? DestinationType => Receiver?.GetInterfaces().SingleOrDefault(i =>
        i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IChannelReceiver<>))?.GenericTypeArguments[0];
}

/// <summary>Local endpoint that accepts deliveries for the specified receiver.</summary>
public sealed class ApplicationEndpoint<TReceiver>() : ApplicationEndpointOptions(typeof(TReceiver), null) where TReceiver : class;

/// <summary>Local receiver and the independent message type accepted by the local writer.</summary>
public sealed class ApplicationEndpoint<TReceiver, TWrite>() : ApplicationEndpointOptions(typeof(TReceiver), typeof(TWrite)) where TReceiver : class;

/// <summary>Local endpoint for a send-only application.</summary>
public sealed class WriterEndpoint<TWrite>() : ApplicationEndpointOptions(null, typeof(TWrite));

/// <summary>A type-checked writer bound to one channel instance. Completion includes the target send.</summary>
public interface IChannelWriter<in T>
{
    /// <summary>Sends once through the declared ToPeer steps. Cancellation or failure does not prove that no bytes were sent.</summary>
    ValueTask WriteAsync(T message, CancellationToken cancellationToken = default);
}
