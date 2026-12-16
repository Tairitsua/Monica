using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;
using Monica.StateStore.UI.Models;

namespace Monica.StateStore.UI.Services.Browser;

public sealed class MemoryStateStoreBrowserApi : StateStoreBrowserApiBase
{
    public override EStateStoreProviderType ProviderType => EStateStoreProviderType.Memory;

    public override EStateStoreBrowserFeatures GetFeatures(IStateStore provider)
    {
        return base.GetFeatures(provider) |
               EStateStoreBrowserFeatures.PatternSearch |
               EStateStoreBrowserFeatures.BulkDelete;
    }

    /// <summary>
    /// Reads the value and its ETag from a single published entry. TTL is a separate observation.
    /// A key that vanished after a scan cannot be edited as a new unversioned value.
    /// </summary>
    public override async Task<StateStoreKeyInfo> LoadKeyAsync(
        IStateStore provider, string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var (value, etag) = await provider.GetStateAndETagAsync<object>(key, cancellationToken);
        if (value is null && string.IsNullOrEmpty(etag))
            return new() { Key = key, IsValueLoaded = true, ReadFailure = StateStoreDiagnosticKeyOutcome.Missing };

        var ttl = await LoadTtlSnapshotAsync(provider, key, cancellationToken);
        return new()
        {
            Key = key,
            RawValue = SerializeValue(value),
            IsValueLoaded = true,
            ETag = etag,
            TTL = ttl.Remaining,
            TTLStatus = ttl.Status
        };
    }

    protected override async Task<StateStoreKeyBrowseResult> BrowsePatternAsync(
        IStateStore provider,
        string pattern,
        int limit,
        CancellationToken cancellationToken)
    {
        var keys = await provider.ScanKeysAsync(pattern, cancellationToken);

        return new StateStoreKeyBrowseResult
        {
            Items = keys.Take(limit).Select(CreateKeyPlaceholder).ToList(),
            TotalCount = keys.Count,
            HasMore = keys.Count > limit,
            AppliedMode = EStateStoreKeySearchMode.PatternScan
        };
    }
}
