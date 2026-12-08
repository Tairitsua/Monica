using System.Text;

namespace Monica.DataChannel.Providers;

/// <summary>Encodes a string or borrows the supplied bytes for a network or serial write.</summary>
public static class TransportPayload
{
    public static ReadOnlyMemory<byte> GetBytes(object? payload) => payload switch
    {
        byte[] bytes => bytes,
        ReadOnlyMemory<byte> bytes => bytes,
        Memory<byte> bytes => bytes,
        string text => Encoding.UTF8.GetBytes(text),
        _ => throw new ArgumentException("Transport payloads must be bytes or a UTF-8 string.", nameof(payload))
    };
}
