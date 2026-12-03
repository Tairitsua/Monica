using System.Net;

namespace Monica.DataChannel.Providers.UDP;

/// <summary>A complete received datagram with its sender. Payload remains valid for the duration of the delivery.</summary>
public sealed record UdpDatagram(ReadOnlyMemory<byte> Payload, IPEndPoint RemoteEndpoint);
