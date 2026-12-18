using System.Globalization;

namespace Monica.StateStore.Providers.Memory;

internal interface IStateEntry
{
    object? Value { get; }
    string ETag { get; }
    DateTimeOffset? ExpiresAt { get; }
}

// Eviction callbacks rely on reference identity. Publish a new entry for every write.
internal sealed class StateEntry<T>(T? value, int version = 0, DateTimeOffset? expiresAt = null) : IStateEntry
{
    public T? Value { get; } = value;
    object? IStateEntry.Value => Value;
    public int Version { get; } = version;
    public string ETag => Version.ToString(CultureInfo.InvariantCulture);
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; } = expiresAt;
}
