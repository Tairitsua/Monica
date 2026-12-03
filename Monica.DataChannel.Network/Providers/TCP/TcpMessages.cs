namespace Monica.DataChannel.Providers.TCP;

/// <summary>A received stream chunk from one connection epoch. Protocol framing may span multiple chunks.</summary>
public sealed record TcpChunk(ReadOnlyMemory<byte> Payload, string? ConnectionName, Guid ConnectionEpoch);

/// <summary>Writes bytes to a client or the named accepted connection. A null name selects all eligible server clients.</summary>
public sealed record TcpWrite(ReadOnlyMemory<byte> Payload, string? ConnectionName = null);
