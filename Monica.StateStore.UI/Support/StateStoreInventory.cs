using Microsoft.Extensions.Localization;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Modules;
using Monica.StateStore.Abstractions;
using Monica.StateStore.UI.Localization;
using Monica.StateStore.UI.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.StateStore.UI.Support;

/// <summary>Groups a State stores workbench's locally observed registrations by their configured destination.</summary>
public sealed class StateStoreInventory(IReadOnlyList<StateStoreProviderInfo> providers)
{
    internal IReadOnlyList<StateStoreProviderInfo> Providers { get; } = providers;

    internal IReadOnlyList<TargetGroup> Targets => _targets ??= Providers
        .GroupBy(TargetIdentity)
        .OrderBy(group => group.First().ProviderType switch
        {
            EStateStoreProviderType.Redis => 0,
            EStateStoreProviderType.Memory => 1,
            EStateStoreProviderType.Dapr => 2,
            _ => 3
        })
        .ThenBy(group => group.First().Target?.DatabaseIndex)
        .ThenBy(group => group.First().Target?.Endpoint, StringComparer.OrdinalIgnoreCase)
        .Select(group => new TargetGroup(group.ToArray()))
        .ToArray();

    private IReadOnlyList<TargetGroup>? _targets;

    internal StateStoreProviderInfo? Resolve(string? identity) =>
        Providers.FirstOrDefault(provider => provider.UniqueId == identity)
        ?? Providers.FirstOrDefault(provider => provider.IsDefaultStateStore)
        ?? Providers.FirstOrDefault();

    internal TargetGroup Group(StateStoreProviderInfo provider) =>
        Targets.First(group => group.Providers.Contains(provider));

    internal bool HasOverlap(StateStoreProviderInfo provider)
    {
        if (provider.ProviderType != EStateStoreProviderType.Redis || provider.Target is not { } target)
            return false;

        var peers = Group(provider).Providers.Where(peer => peer != provider);
        if (string.IsNullOrEmpty(target.KeyPrefix)) return peers.Any();

        // Fallback is reported independently. The other registration's explicit prefix is still useful scope evidence.
        return peers.Any(peer => peer.ProfileResolution != ModuleOptionProfileResolution.DefaultFallback
            && provider.ProfileResolution != ModuleOptionProfileResolution.DefaultFallback
            && peer.Target?.KeyPrefix is { Length: > 0 } otherPrefix
            && (target.KeyPrefix == otherPrefix || target.KeyPrefix.StartsWith(otherPrefix + ":", StringComparison.Ordinal)
                || otherPrefix.StartsWith(target.KeyPrefix + ":", StringComparison.Ordinal)));
    }

    internal bool IsIsolated(StateStoreProviderInfo provider) =>
        provider.ProviderType == EStateStoreProviderType.Memory
        || provider.Target?.KeyPrefix is { Length: > 0 } && !HasOverlap(provider)
            && provider.ProfileResolution != ModuleOptionProfileResolution.DefaultFallback;

    internal static MoVisualRole Role(StateStoreProviderInfo provider) => provider.ProviderType switch
    {
        EStateStoreProviderType.Redis => MoVisualRole.Primary,
        EStateStoreProviderType.Memory => MoVisualRole.Info,
        EStateStoreProviderType.Dapr => MoVisualRole.Third,
        _ => MoVisualRole.Neutral
    };

    internal static string TargetLabel(StateStoreProviderInfo provider, IStringLocalizer<StateStoreResource> l)
    {
        if (provider.ProviderType == EStateStoreProviderType.Redis && provider.Target is { } target)
            return l["Evidence:RedisTarget", l[target.ConnectionKind switch
            {
                "Sentinel" => "Evidence:RedisConnection:Sentinel",
                "Cluster" => "Evidence:RedisConnection:Cluster",
                _ => "Evidence:RedisConnection:Normal"
            }], target.DatabaseIndex?.ToString() ?? l["Evidence:NotSupplied"].Value];
        if (provider.ProviderType == EStateStoreProviderType.Dapr && provider.Target is { } dapr)
            return l["Evidence:DaprTarget", dapr.Endpoint];
        return l[provider.ProviderType == EStateStoreProviderType.Memory ? "Evidence:MemoryTarget" : "Evidence:UnknownTarget"];
    }

    internal static string PrefixLabel(StateStoreProviderInfo provider, IStringLocalizer<StateStoreResource> l) =>
        provider.ProviderType == EStateStoreProviderType.Redis && provider.Target is { } target
            ? string.IsNullOrEmpty(target.KeyPrefix) ? l["Evidence:NoPrefix"] : target.KeyPrefix + ":*"
            : l["Evidence:NoPrefixBoundary"];

    internal static string ProfileLabel(StateStoreProviderInfo provider, bool mayInspectOptions) =>
        !provider.HasOptionDiagnostics ? "Evidence:ProfileShared" : !mayInspectOptions ? "Evidence:ProfileDenied" :
        provider.ProfileResolution switch
        {
            ModuleOptionProfileResolution.Named => "Evidence:ProfileExplicit",
            ModuleOptionProfileResolution.DefaultFallback => "Evidence:ProfileFallback",
            _ => "Evidence:ProfileDefault"
        };

    internal static MoVisualRole ProfileRole(StateStoreProviderInfo provider, bool mayInspectOptions) =>
        provider.HasOptionDiagnostics && !mayInspectOptions
        || provider.ProfileResolution == ModuleOptionProfileResolution.DefaultFallback ? MoVisualRole.Warning
        : provider.ProfileResolution == ModuleOptionProfileResolution.Named ? MoVisualRole.Success : MoVisualRole.Neutral;

    internal static bool Supports(StateStoreProviderInfo provider, EStateStoreBrowserFeatures feature) =>
        provider.BrowserFeatures.HasFlag(feature);

    internal static bool IsBlocked(EStateStoreBrowserFeatures feature, ModuleStateStoreUIOption options) => feature switch
    {
        EStateStoreBrowserFeatures.Create => !options.AllowKeyCreation,
        EStateStoreBrowserFeatures.Update => !options.AllowKeyEditing,
        EStateStoreBrowserFeatures.Delete or EStateStoreBrowserFeatures.BulkDelete => !options.AllowKeyDeletion,
        _ => false
    };

    internal static readonly (EStateStoreBrowserFeatures Feature, string Key, string Abbreviation)[] Features =
    [
        (EStateStoreBrowserFeatures.ExactLookup, "KeyExplorer:Labels:ExactLookupMode", "Evidence:PipExact"),
        (EStateStoreBrowserFeatures.PatternSearch, "KeyExplorer:Labels:PatternSearchMode", "Evidence:PipScan"),
        (EStateStoreBrowserFeatures.ValuePreview, "KeyExplorer:Labels:ValuePreview", "Evidence:PipView"),
        (EStateStoreBrowserFeatures.Create, "KeyExplorer:Actions:Create", "Evidence:PipCreate"),
        (EStateStoreBrowserFeatures.Update, "KeyExplorer:Actions:Edit", "Evidence:PipEdit"),
        (EStateStoreBrowserFeatures.Delete, "KeyExplorer:Actions:Delete", "Evidence:PipDelete"),
        (EStateStoreBrowserFeatures.BulkDelete, "Workbench:BulkDelete", "Evidence:PipBulk"),
        (EStateStoreBrowserFeatures.TimeToLive, "KeyExplorer:Detail:Labels:TTL", "Evidence:PipTtl")
    ];

    private static (EStateStoreProviderType, string?, string?, int?, string?) TargetIdentity(StateStoreProviderInfo provider) =>
        (provider.ProviderType, provider.Target?.ConnectionKind, provider.Target?.Endpoint, provider.Target?.DatabaseIndex,
            provider.ProviderType == EStateStoreProviderType.Memory || provider.Target is not null ? null : provider.UniqueId);

    internal sealed record TargetGroup(IReadOnlyList<StateStoreProviderInfo> Providers)
    {
        internal StateStoreProviderInfo Representative => Providers[0];
    }
}
