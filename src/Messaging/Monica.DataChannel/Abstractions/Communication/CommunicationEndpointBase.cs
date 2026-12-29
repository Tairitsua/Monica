using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Abstractions.Communication;

/// <summary>Host-owned transport. Each successful initialization is paired with release before the next attempt.</summary>
public abstract class CommunicationEndpointBase
{
    private protected CommunicationEndpointBase() { }

    /// <summary>The owning channel, attached before initialization.</summary>
    public ChannelPipeline Pipe { get; internal set; } = null!;
    internal ChannelFlow Ingress { get; set; }

    /// <summary>Opens the resources selected by the channel flow. Ingress waits for both endpoints to finish startup.</summary>
    public virtual Task InitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Releases resources after drain or failed initialization. A failed release is retried on the same instance.</summary>
    public virtual Task DisposeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    internal abstract Task DispatchAsync(object? message, ChannelWriteContext context);
    internal Task DeliverFrameAsync(object? frame, CancellationToken token) => Pipe.DeliverAsync(Ingress, frame, token);
}

/// <summary>Transport boundary for one declared source and destination type.</summary>
public abstract class CommunicationEndpointBase<TRead, TWrite> : CommunicationEndpointBase
{
    /// <summary>Delivers a received message and returns its filter result after all delivery resources have been released.</summary>
    protected Task<FilterResult> DeliverMessageAsync(TRead message, CancellationToken token) =>
        Pipe.DeliverAsync(Ingress, message, token);

    /// <summary>Writes one message. Return only after transport completion. Input-only providers need no implementation.</summary>
    protected virtual Task WriteAsync(TWrite message, ChannelWriteContext context) =>
        throw new NotSupportedException($"{GetType().Name} does not support output.");

    internal sealed override Task DispatchAsync(object? message, ChannelWriteContext context) =>
        WriteAsync((TWrite)message!, context);
}
