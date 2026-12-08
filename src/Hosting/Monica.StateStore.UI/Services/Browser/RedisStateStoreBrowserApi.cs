using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;
using Monica.StateStore.UI.Models;

namespace Monica.StateStore.UI.Services.Browser;

public sealed class RedisStateStoreBrowserApi : StateStoreBrowserApiBase
{
    public override EStateStoreProviderType ProviderType => EStateStoreProviderType.Redis;

    public override EStateStoreBrowserFeatures GetFeatures(IStateStore provider)
    {
        return base.GetFeatures(provider) |
               EStateStoreBrowserFeatures.PatternSearch |
               EStateStoreBrowserFeatures.BulkDelete;
    }

    public override async Task<StateStoreKeyInfo> LoadKeyAsync(
        IStateStore provider, string key, CancellationToken cancellationToken = default)
    {
        if (provider is not IStateStoreDiagnosticKeyReader reader)
        {
            return await base.LoadKeyAsync(provider, key, cancellationToken);
        }

        var state = await reader.ReadDiagnosticKeyAsync(key, cancellationToken);
        return new StateStoreKeyInfo
        {
            Key = key,
            RawValue = state.RawValue,
            ETag = state.ETag,
            IsValueLoaded = true,
            TTL = state.Ttl?.Remaining,
            TTLStatus = state.Ttl?.Status ?? EStateStoreKeyTtlStatus.Unknown,
            ReadFailure = state.Outcome == StateStoreDiagnosticKeyOutcome.Found ? null : state.Outcome
        };
    }

    protected override async Task<StateStoreKeyBrowseResult> BrowseExactKeyAsync(
        IStateStore provider, string key, CancellationToken cancellationToken)
    {
        if (provider is not IStateStoreDiagnosticKeyReader)
        {
            return await base.BrowseExactKeyAsync(provider, key, cancellationToken);
        }

        var item = await LoadKeyAsync(provider, key, cancellationToken);
        return item.ReadFailure == StateStoreDiagnosticKeyOutcome.Missing
            ? new() { AppliedMode = EStateStoreKeySearchMode.ExactKey, Outcome = EStateStoreKeyBrowseOutcome.Missing }
            : new() { AppliedMode = EStateStoreKeySearchMode.ExactKey, TotalCount = 1, Items = [item] };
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
