using Monica.ServiceDiscovery.Abstractions;

namespace Monica.ServiceDiscovery.UI.UIServiceDiscovery.State;

/// <summary>Projects registered addresses for presentation without mutating captured evidence.</summary>
internal static class DiscoveryListeningAddresses
{
    internal static bool IsKey(string key) =>
        key.Equals(IServiceDiscoveryClientInfo.LISTENING_ADDRESS_METADATA_KEY, StringComparison.OrdinalIgnoreCase)
        || key.Equals("K8S_LISTENING_ADDRESSES", StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<Uri> Read(IReadOnlyDictionary<string, string> metadata) =>
        metadata.Where(entry => IsKey(entry.Key)).SelectMany(entry => Parse(entry.Value));

    internal static string? Summary(IReadOnlyDictionary<string, string> metadata, bool hidden)
    {
        if (hidden) return null;
        var text = string.Join("; ", Read(metadata).Select(address => address.AbsoluteUri).Distinct(StringComparer.Ordinal));
        return text.Length == 0 ? null : text;
    }

    internal static IEnumerable<KeyValuePair<string, string>> VisibleMetadata(
        IReadOnlyDictionary<string, string> metadata, bool hidden)
    {
        foreach (var entry in metadata)
        {
            if (!IsKey(entry.Key))
            {
                yield return entry;
                continue;
            }

            if (hidden) continue;
            var text = string.Join("; ", Parse(entry.Value).Select(address => address.AbsoluteUri));
            if (text.Length > 0) yield return new(entry.Key, text);
        }
    }

    private static IEnumerable<Uri> Parse(string value)
    {
        foreach (var part in value.Split([';', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Uri.TryCreate(part, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
                && address.Host.Length > 0 && address.Port > 0 && address.UserInfo.Length == 0)
                yield return address;
        }
    }
}
