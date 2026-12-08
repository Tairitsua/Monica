using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Monica.Configuration.Exceptions;
using Monica.Core.Configuration;
using Monica.Configuration.Binding;

namespace Monica.Configuration.Services.Support;

/// <summary>Captures the shape and values contributing to a reviewed configuration section.</summary>
internal static class ConfigurationProviderFingerprint
{
    private static readonly byte[] VALIDATION_FINGERPRINT_SALT = RandomNumberGenerator.GetBytes(32);

    internal static string CaptureProviderFingerprint(IConfigurationProvider provider, string path, bool includeShapes = true)
    {
        if (provider is ChainedConfigurationProvider) provider = new ValidationProviderView(provider, null, string.Empty);
        var entries = new List<string>();
        var ancestor = path;
        while (ancestor.Length > 0)
        {
            var separator = ancestor.LastIndexOf(':');
            ancestor = separator < 0 ? string.Empty : ancestor[..separator];
            if (provider.TryGet(ancestor, out var value)) entries.Add(JsonSerializer.Serialize(new { ancestor, value }));
            if (includeShapes && provider is IConfigurationValueShapeProvider shapes && shapes.TryGetShape(ancestor, out var shape))
                entries.Add($"ancestor-shape:{ancestor}:{shape}");
        }
        CaptureProviderValues(provider, path, entries, new HashSet<string>(StringComparer.OrdinalIgnoreCase), includeShapes);
        return Fingerprint(string.Join("\n", entries));
    }

    internal static bool MatchesFile(IConfigurationProvider persisted, IConfigurationProvider loaded, string path)
    {
        // Standard JSON providers retain only flattened keys. Frozen copies infer container shapes
        // for binding, but those inferred shapes cannot be compared as explicit file metadata.
        var hasShapes = loaded is ConfigurationProviderSnapshot snapshot
            ? typeof(IConfigurationValueShapeProvider).IsAssignableFrom(snapshot.Origin.ProviderType)
            : loaded is IConfigurationValueShapeProvider;
        return CaptureProviderFingerprint(persisted, path, hasShapes) == CaptureProviderFingerprint(loaded, path, hasShapes);
    }

    internal static string CaptureContributionFingerprint(IConfigurationProvider provider, string path)
    {
        // The Monica provider merges multiple definition projections. Ancestors can belong to another
        // definition; this comparison owns only this document's subtree. Adoption guards still freeze ancestors.
        var entries = new List<string>();
        CaptureProviderValues(provider, path, entries, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return Fingerprint(string.Join("\n", entries));
    }

    private static void CaptureProviderValues(IConfigurationProvider provider, string path,
        ICollection<string> entries, ISet<string> visited, bool includeShapes = true)
    {
        if (!visited.Add(path)) throw new ConfigurationValidationFailedException("A provider exposes a cyclic configuration tree.");
        if (provider.TryGet(path, out var value)) entries.Add(JsonSerializer.Serialize(new { path, value }));
        if (includeShapes && provider is IConfigurationValueShapeProvider shapes && shapes.TryGetShape(path, out var shape))
            entries.Add($"shape:{path}:{shape}");
        foreach (var key in provider.GetChildKeys([], string.IsNullOrEmpty(path) ? null : path).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            CaptureProviderValues(provider, string.IsNullOrEmpty(path) ? key : $"{path}:{key}", entries, visited, includeShapes);
    }

    internal static string Fingerprint(string text)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(VALIDATION_FINGERPRINT_SALT);
        hash.AppendData(Encoding.UTF8.GetBytes(text));
        return $"sha256:{Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()}";
    }

    // The candidate root owns these wrappers, never the production providers or their reload lifecycle.
    internal sealed class ValidationProviderView(IConfigurationProvider original, IConfigurationProvider? replacement, string prefix)
        : IConfigurationProvider, IConfigurationValueShapeProvider
    {
        private readonly ConfigurationShapeView? _chainedView = original is ChainedConfigurationProvider
            { Configuration: IConfigurationRoot chained } ? new ConfigurationShapeView(chained) : null;
        private bool IsTarget(string key) => prefix.Length == 0 || key.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase);
        public bool TryGet(string key, out string? value)
        {
            if (replacement is not null && IsTarget(key)) return replacement.TryGet(key, out value);
            if (_chainedView is null) return original.TryGet(key, out value);
            if (_chainedView.TryGetShape(key, out _))
            {
                value = _chainedView.GetSection(key).Value;
                return true;
            }
            value = null;
            return false;
        }
        public bool TryGetShape(string path, out ConfigurationValueShape shape)
        {
            var provider = replacement is not null && IsTarget(path) ? replacement : original;
            if (provider is IConfigurationValueShapeProvider shapes) return shapes.TryGetShape(path, out shape);
            if (ReferenceEquals(provider, original) && _chainedView is not null) return _chainedView.TryGetShape(path, out shape);
            shape = default;
            return false;
        }
        public IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath) =>
            replacement is not null && IsTarget(parentPath ?? string.Empty)
                ? replacement.GetChildKeys(earlierKeys, parentPath)
                : _chainedView is not null
                    ? _chainedView.GetSection(parentPath ?? string.Empty).GetChildren().Select(static child => child.Key)
                        .Concat(earlierKeys).Order(ConfigurationKeyComparer.Instance)
                    : original.GetChildKeys(earlierKeys, parentPath);
        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);
        public void Load() { }
        public void Set(string key, string? value) => throw new NotSupportedException("Validation views are read-only.");
    }
}
