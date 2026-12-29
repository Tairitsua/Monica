using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Providers;

/// <summary>Splits stream chunks into zero or more complete protocol messages. Retained fragments must own their memory.</summary>
public interface IChannelFramer<T>
{
    /// <summary>Consumes bytes in stream order. Returned messages remain valid until the next append.</summary>
    IReadOnlyList<T> Append(ReadOnlySpan<byte> bytes);
}

/// <summary>Creates fresh framing state per provider-defined input lifetime.</summary>
public abstract class ChannelFraming
{
    private protected ChannelFraming() { }
    internal abstract Type FrameType { get; }
    internal abstract ChannelFraming ForEndpoint();
    internal int ActiveReaders;
    internal Type? ObservedDecoder;
    /// <summary>Creates the decoder for one connection or port-open epoch.</summary>
    /// <param name="pipeline">Owning pipeline for decoder failures, omitted for a standalone decoder.</param>
    public abstract FrameReader CreateReader(ChannelPipeline? pipeline = null);

    /// <summary>Declares an application frame type and its state factory.</summary>
    public static ChannelFraming Create<T>(Func<IChannelFramer<T>> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return new Framing<T>(create);
    }

    private sealed class Framing<T>(Func<IChannelFramer<T>> create) : ChannelFraming
    {
        internal override Type FrameType => typeof(T);
        internal override ChannelFraming ForEndpoint() => new Framing<T>(create);

        public override FrameReader CreateReader(ChannelPipeline? pipeline = null)
        {
            var decoder = create() ?? throw new InvalidOperationException("Framing factory returned null.");
            Volatile.Write(ref ObservedDecoder, decoder.GetType());
            Interlocked.Increment(ref ActiveReaders);
            return new Reader<T>(decoder, this, pipeline);
        }
    }

    private sealed class Reader<T>(IChannelFramer<T> framer, ChannelFraming owner, ChannelPipeline? pipeline) : FrameReader
    {
        private int _disposed;
        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                if (framer is IAsyncDisposable asynchronous) await asynchronous.DisposeAsync();
                else if (framer is IDisposable disposable) disposable.Dispose();
            }
            finally { Interlocked.Decrement(ref owner.ActiveReaders); }
        }

        public override async ValueTask DeliverAsync(ReadOnlyMemory<byte> bytes, Func<object?, CancellationToken, Task> deliver, CancellationToken token)
        {
            IReadOnlyList<T> frames;
            try { frames = framer.Append(bytes.Span); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (pipeline is not null)
            {
                pipeline.Logger.LogError(error, "Frame decoding failed in {ComponentType} on {ChannelId} {ChannelInstanceId}.",
                    framer.GetType().FullName, pipeline.Id, pipeline.InstanceId);
                throw;
            }
            foreach (var frame in frames)
            {
                token.ThrowIfCancellationRequested();
                await deliver(frame, token);
            }
        }
    }
}

/// <summary>State owned by a single input stream. Calls are serialized by the transport read loop.</summary>
public abstract class FrameReader : IAsyncDisposable
{
    /// <summary>Releases the decoder after the read loop has completed.</summary>
    public abstract ValueTask DisposeAsync();
    /// <summary>Awaits each frame's pipeline before consuming more stream data.</summary>
    public abstract ValueTask DeliverAsync(ReadOnlyMemory<byte> bytes, Func<object?, CancellationToken, Task> deliver, CancellationToken token);
}

internal interface IFramingDeclaration
{
    string? Lifetime { get; }
    ChannelFraming? Framing { get; }
}

/// <summary>Transport with an optional receive-side protocol decoder.</summary>
public abstract class FramedTransportOptions<TEndpoint, TRead, TWrite> : TransportOptions<TEndpoint, TRead, TWrite>, IFramingDeclaration
    where TEndpoint : CommunicationEndpointBase<TRead, TWrite>
{
    /// <summary>Optional framing applied only to typed ingress. A null value delivers the provider's raw message.</summary>
    public ChannelFraming? Framing { get; set; }
    /// <summary>Identifies the transport boundary that resets a decoder.</summary>
    protected virtual string FramingLifetime => "Connection";
    string? IFramingDeclaration.Lifetime => Framing is null ? null : FramingLifetime;
    /// <inheritdoc />
    protected override TransportOptions CopyForChannel()
    {
        var copy = (FramedTransportOptions<TEndpoint, TRead, TWrite>)base.CopyForChannel();
        copy.Framing = Framing?.ForEndpoint();
        return copy;
    }

    /// <inheritdoc />
    protected override Type ReadType => Framing?.FrameType ?? base.ReadType;
}
