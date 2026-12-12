using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core;
using Monica.Core.Extensions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.Core.Modularity.Services;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.EventBus.UI.Localization;
using Monica.EventBus.UI.UIEventBus.Models;
using Monica.EventBus.UI.UIEventBus.State;
using Monica.Modules;

namespace Monica.EventBus.UI.UIEventBus.Support;

/// <summary>
/// EventBus Provider Discovery Service - Provides Provider discovery and information query
/// </summary>
public class EventBusProviderDiscoveryService(
    IServiceProvider serviceProvider,
    MonicaApplication application,
    IEventSubscriptionRegistry subscriptionManager,
    ITopicSubscriptionStatusStore topicStatusStore,
    IStringLocalizer<EventBusResource> localizer,
    ILogger<EventBusProviderDiscoveryService> logger)
{
    /// <summary>
    /// Cached provider snapshots for efficient lookup
    /// </summary>
    private IReadOnlyList<ModuleRuntimeSnapshot>? _providerSnapshots;
    private ModuleRuntimeSnapshot? _eventBusSnapshot;

    /// <summary>
    /// Gets or initializes the cached provider snapshots
    /// </summary>
    private IReadOnlyList<ModuleRuntimeSnapshot> ProviderSnapshots =>
        _providerSnapshots ??= application.Modules.GetModuleProviders(typeof(ModuleEventBus));

    private ModuleRuntimeSnapshot? EventBusSnapshot =>
        _eventBusSnapshot ??= application.Modules.RuntimeSnapshots.FirstOrDefault(snapshot =>
            snapshot.ModuleType == typeof(ModuleEventBus));

    #region Provider Discovery

    /// <summary>
    /// Gets registered providers with counts from the visible subscriptions and reported topic states.
    /// </summary>
    public Result<List<EventBusProviderInfo>> GetRegisteredProviders()
    {
        var result = GetProviderRegistrations();
        if (result.IsFailure() || result.Data is not { } providers) return result;

        try
        {
            var subscriptions = subscriptionManager.GetAll().AsEnumerable()
                .Where(subscription => !EventBusTestMetadataKeys.IsTestListenerSubscription(subscription))
                .Select(subscription => (subscription.Scope, subscription.ServiceKey, subscription.State));
            IReadOnlyList<TopicSubscriptionStatus> topics = providers.Any(provider => provider.IsDistributed)
                ? topicStatusStore.GetAll()
                : [];
            PopulateCounts(providers, subscriptions, topics);
            return result;
        }
        catch (Exception ex)
        {
            return DiscoveryFailure(ex);
        }
    }

    /// <summary>Creates fresh provider descriptions so the caller can supply counts from its own capture.</summary>
    internal Result<List<EventBusProviderInfo>> GetProviderRegistrations()
    {
        try
        {
            var providers = new List<EventBusProviderInfo>();

            // Inspect registrations without constructing gateways, transports or external clients.
            var inspector = serviceProvider.GetRequiredService<IServiceProviderIsService>();
            var keyedInspector = serviceProvider.GetService<IServiceProviderIsKeyedService>();
            if (inspector.IsService(typeof(ILocalEventBus)))
                providers.Add(CreateLocalProviderInfo(null));
            if (inspector.IsService(typeof(IDistributedEventBus)) && inspector.IsService(typeof(IEventTransport)))
                providers.Add(CreateDistributedProviderInfo(null));

            var keys = application.Modules.GetKeyedServiceKeys(typeof(ModuleEventBus))
                .Concat(ProviderSnapshots.SelectMany(snapshot => application.Modules.GetKeyedServiceKeys(snapshot.ModuleType)))
                .Concat(subscriptionManager.GetAll().Select(subscription => subscription.ServiceKey).OfType<string>())
                .Distinct(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (keyedInspector?.IsKeyedService(typeof(ILocalEventBus), key) == true)
                    providers.Add(CreateLocalProviderInfo(key));
                if (keyedInspector?.IsKeyedService(typeof(IDistributedEventBus), key) == true &&
                    keyedInspector.IsKeyedService(typeof(IEventTransport), key))
                    providers.Add(CreateDistributedProviderInfo(key));
            }

            return Result.Success(providers);
        }
        catch (Exception ex)
        {
            return DiscoveryFailure(ex);
        }
    }

    /// <summary>Populates fresh provider descriptions once from the caller's visible subscriptions and topic statuses.</summary>
    internal static void PopulateCounts(
        IReadOnlyList<EventBusProviderInfo> providers,
        IEnumerable<(EventSubscriptionScope Scope, string? ServiceKey, EventSubscriptionState State)> subscriptions,
        IReadOnlyList<TopicSubscriptionStatus> topics)
    {
        var byKey = providers.ToDictionary(provider => (
            provider.IsDistributed ? EventSubscriptionScope.Distributed : EventSubscriptionScope.Local, provider.ServiceKey));
        foreach (var (scope, key, state) in subscriptions)
        {
            if (!byKey.TryGetValue((scope, key), out var provider)) continue;
            provider.SubscriptionCount++;
            if (state == EventSubscriptionState.Active) provider.ActiveSubscriptionCount++;
        }

        foreach (var topic in topics)
        {
            if (topic.State is not (TopicSubscriptionRuntimeState.Recovering or TopicSubscriptionRuntimeState.Failed)) continue;
            if (byKey.TryGetValue((EventSubscriptionScope.Distributed, topic.ServiceKey), out var provider))
                provider.UnhealthyTopicCount++;
        }
    }

    /// <summary>
    /// Get Local Provider based on service key
    /// </summary>
    public Result<ILocalEventBus> GetLocalProvider(string? serviceKey)
    {
        try
        {
            ILocalEventBus? provider = serviceKey == null
                ? serviceProvider.GetService<ILocalEventBus>()
                : serviceProvider.GetKeyedService<ILocalEventBus>(serviceKey);

            if (provider == null)
            {
                return Result.Failure<ILocalEventBus>(localizer[
                    "Services:Providers:LocalNotFound",
                    serviceKey ?? localizer["Services:Common:DefaultProviderKey"].Value]);
            }

            return Result.Success(provider);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "获取 Local Provider 失败: {Key}", serviceKey);
            return Result.Failure<ILocalEventBus>(localizer["Services:Providers:GetProviderFailed", ex.GetMessageRecursively()]);
        }
    }

    /// <summary>
    /// Get Distributed Provider based on service key
    /// </summary>
    public Result<IDistributedEventBus> GetDistributedProvider(string? serviceKey)
    {
        try
        {
            IDistributedEventBus? provider = serviceKey == null
                ? serviceProvider.GetService<IDistributedEventBus>()
                : serviceProvider.GetKeyedService<IDistributedEventBus>(serviceKey);

            if (provider == null || (serviceKey == null
                    ? serviceProvider.GetService<IEventTransport>()
                    : serviceProvider.GetKeyedService<IEventTransport>(serviceKey)) is null)
            {
                return Result.Failure<IDistributedEventBus>(localizer[
                    "Services:Providers:DistributedNotFound",
                    serviceKey ?? localizer["Services:Common:DefaultProviderKey"].Value]);
            }

            return Result.Success(provider);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "获取 Distributed Provider 失败: {Key}", serviceKey);
            return Result.Failure<IDistributedEventBus>(localizer["Services:Providers:GetProviderFailed", ex.GetMessageRecursively()]);
        }
    }

    #endregion

    #region Private Methods

    private EventBusProviderInfo CreateLocalProviderInfo(string? serviceKey)
    {
        return new EventBusProviderInfo
        {
            ServiceKey = serviceKey,
            ProviderType = EventBusProviderKind.Local,
            Capabilities = EventBusProviderCapabilities.None,
            IsDistributed = false,
            ImplementationType = EventBusSnapshot?.ModuleType.Name ?? localizer["Shared:Labels:Unknown"].Value,
            OptionDiagnosticsTarget = EventBusSnapshot is { } snapshot
                ? new ModuleOptionDiagnosticsTarget(
                    snapshot.ModuleKey,
                    ModuleOptionProfileSelector.Default)
                : null
        };
    }

    private EventBusProviderInfo CreateDistributedProviderInfo(string? serviceKey)
    {
        var (providerType, capabilities, providerSnapshot) = GetDistributedProviderMetadata(serviceKey);

        return new EventBusProviderInfo
        {
            ServiceKey = serviceKey,
            ProviderType = providerType,
            Capabilities = capabilities,
            IsDistributed = true,
            ImplementationType = providerSnapshot?.ModuleType.Name ?? localizer["Shared:Labels:Unknown"].Value,
            OptionDiagnosticsTarget = providerSnapshot is null
                ? null
                : new ModuleOptionDiagnosticsTarget(
                    providerSnapshot.ModuleKey,
                    serviceKey is null
                        ? ModuleOptionProfileSelector.Default
                        : ModuleOptionProfileSelector.NamedOrDefault(serviceKey))
        };
    }

    /// <summary>
    /// Gets provider metadata from the registered IEventBusProviderModule
    /// </summary>
    private (
        EventBusProviderKind ProviderType,
        EventBusProviderCapabilities Capabilities,
        ModuleRuntimeSnapshot? ProviderSnapshot) GetDistributedProviderMetadata(
        string? serviceKey)
    {
        // A named module registration identifies its provider family. Multiple candidates remain unknown;
        // opening diagnostics must not instantiate clients to guess the winning transport implementation.
        var candidates = ProviderSnapshots.Where(snapshot => snapshot.ModuleInstance is IEventBusProviderModule &&
            (serviceKey is null || application.Modules.GetKeyedServiceKeys(snapshot.ModuleType).Contains(serviceKey)))
            .ToArray();
        if (candidates.Length == 1 && candidates[0].ModuleInstance is IEventBusProviderModule provider)
            return (provider.ProviderType, provider.Capabilities, candidates[0]);
        return (EventBusProviderKind.Unknown, EventBusProviderCapabilities.None, null);
    }

    private Result<List<EventBusProviderInfo>> DiscoveryFailure(Exception ex)
    {
        logger.LogError(ex, "获取已注册 EventBus Provider 失败");
        return Result.Failure<List<EventBusProviderInfo>>(localizer["Services:Providers:GetRegisteredFailed", ex.GetMessageRecursively()]);
    }

    #endregion
}
