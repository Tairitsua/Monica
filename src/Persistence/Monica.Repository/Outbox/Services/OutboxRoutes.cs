using Monica.EventBus.Models;

namespace Monica.Repository.Outbox.Services;

// Snapshot the host's configured keys without activating transports or opening external connections.
internal sealed class OutboxRoutes
{
    private readonly string[] _keys;
    private readonly string[] _sharedKeys;

    public OutboxRoutes(IEnumerable<EventTransportRegistration> registrations, string?[] transportKeys)
    {
        _keys = transportKeys.Select(key => key ?? string.Empty).ToArray();
        var shared = registrations.Where(route => route.Locality == EventTransportLocality.CrossHost)
            .Select(route => route.ServiceKey ?? string.Empty);
        _sharedKeys = _keys.Intersect(shared, StringComparer.Ordinal).ToArray();
    }

    public string[] GetKeys(bool shared) => shared ? _sharedKeys : _keys;

    public void EnsureSupported(string key, bool shared)
    {
        if (!GetKeys(shared).Contains(key, StringComparer.Ordinal))
            throw new InvalidOperationException($"Bus '{(key.Length == 0 ? "default" : key)}' requires a configured " +
                (shared ? "cross-host transport for a shared Outbox." : "transport for this Outbox."));
    }
}
