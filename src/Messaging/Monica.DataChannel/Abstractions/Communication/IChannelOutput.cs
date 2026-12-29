using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Abstractions.Communication;

/// <summary>Implemented by transports that report their exact write boundary through the delivery context.</summary>
/// <remarks>Call <see cref="ChannelWriteContext.BeginWrite"/> just before I/O, then
/// <see cref="ChannelWriteContext.CompleteWrite"/> after all selected targets succeed.
/// Other endpoints are conservatively considered in flight upon dispatch.</remarks>
public interface IChannelOutput
{
    /// <summary>Whether a live output resource exists. Null means its availability cannot be determined.</summary>
    bool? IsOutputAvailable { get; }
}
