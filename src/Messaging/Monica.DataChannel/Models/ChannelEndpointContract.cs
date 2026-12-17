using Monica.Core.Diagnostics;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers;

namespace Monica.DataChannel.Models;

/// <summary>Declared endpoint capabilities for the active directions, independent of current connectivity.</summary>
/// <param name="SourceType">Type emitted by this endpoint, if enabled.</param>
/// <param name="DestinationType">Type accepted by this endpoint, if enabled.</param>
/// <param name="ReceiverType">Local application handler for received messages, if configured.</param>
/// <param name="FrameType">Frame emitted by an enabled decoder.</param>
/// <param name="FramingLifetime">Transport boundary that resets decoder state, if framing is enabled.</param>
/// <param name="ActiveReaders">Observed open decoders owned by this endpoint.</param>
/// <param name="FramerType">Most recently observed decoder type on this endpoint.</param>
/// <param name="IsApplication">Whether the endpoint is a declared application receiver or writer.</param>
public sealed record ChannelEndpointContract(string? SourceType, string? DestinationType, string? ReceiverType,
    string? FrameType, string? FramingLifetime, bool IsApplication, int? ActiveReaders, string? FramerType)
{
    internal static ChannelEndpointContract From(CommunicationOptions endpoint, ChannelDeliveryPlan? outgoing, ChannelDeliveryPlan? incoming, bool isApplication = false)
    {
        var source = outgoing?.SourceType.GetCleanName();
        var declaration = outgoing is null ? null : endpoint as IFramingDeclaration;
        var framing = declaration?.Framing;
        var receiver = incoming is { HasReceiver: true } ? incoming.Steps[^1].ComponentType.GetCleanName() : null;
        return new(source, incoming?.DestinationType.GetCleanName(), receiver, framing is null ? null : source, declaration?.Lifetime, isApplication,
            framing is null ? null : Volatile.Read(ref framing.ActiveReaders),
            framing is null ? null : Volatile.Read(ref framing.ObservedDecoder)?.GetCleanName());
    }
}
