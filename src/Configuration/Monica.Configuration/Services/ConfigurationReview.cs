using Monica.Configuration.Exceptions;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal static class ConfigurationReview
{
    internal static IReadOnlyDictionary<string, long> RequireVersions(IReadOnlyDictionary<string, long> versions,
        IReadOnlyDictionary<string, ConfigurationTargetDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var expected = versions.ToDictionary(StringComparer.OrdinalIgnoreCase);
        if (expected.Count != documents.Count || documents.Any(item =>
                !expected.TryGetValue(item.Key, out var version) || version != (item.Value.Version ?? 0)))
            throw new ConfigurationConcurrencyConflictException("The reviewed configuration changed. Refresh the preview.");
        return expected;
    }
}
