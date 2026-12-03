using System.Collections.Concurrent;

namespace Monica.Kafka;

/// <summary>Tracks local transport registrations for the lifetime of their running endpoints and subscriptions.</summary>
/// <remarks>Optional host-owned service. Registration and removal never call the broker or perform management I/O.</remarks>
public sealed class KafkaRuntimeBindings
{
    private readonly ConcurrentDictionary<long, KafkaRuntimeBinding> _entries = new();
    private long _nextId;

    /// <summary>Registers one transport instance. Disposing its handle withdraws only that instance.</summary>
    public IDisposable Register(KafkaRuntimeBinding binding)
    {
        var id = Interlocked.Increment(ref _nextId);
        _entries.TryAdd(id, binding);
        return new Registration(this, id);
    }

    /// <summary>Returns detached bindings for this host, including output-only DataChannels.</summary>
    public IReadOnlyList<KafkaRuntimeBinding> Capture() => _entries.Values.ToArray();

    private sealed class Registration(KafkaRuntimeBindings owner, long id) : IDisposable
    {
        public void Dispose() => owner._entries.TryRemove(id, out _);
    }
}

/// <summary>Local Kafka route for an active transport. ChannelId is null for EventBus. GroupId is null for output-only routes.</summary>
/// <remarks>Bootstrap addresses and security protocol are server-side matching inputs. Do not include credentials.</remarks>
public sealed record KafkaRuntimeBinding(string? ClusterId, string BootstrapServers, string? SecurityProtocol,
    string Topic, string? GroupId, string? ChannelId);
