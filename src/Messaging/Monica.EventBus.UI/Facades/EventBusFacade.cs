using Monica.Core.Authorization;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.EventBus.UI.UIEventBus.Models;
using Monica.EventBus.UI.UIEventBus.State;
using Monica.EventBus.UI.UIEventBus.Support;
using Monica.Modules;

namespace Monica.EventBus.UI.Facades;

/// <summary>Scoped operator access to host-owned subscription and provider diagnostics.</summary>
public sealed class EventBusFacade(
    IPermissionAuthorizer authorizer,
    EventBusMonitorService monitor,
    EventBusProviderDiscoveryService providers)
{
    /// <summary>Lists visible subscriptions.</summary>
    public async Task<Result<List<SubscriptionViewModel>>> GetAllSubscriptionsAsync()
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<SubscriptionViewModel>>();

        return await monitor.GetAllSubscriptionsAsync();
    }

    /// <summary>Looks up one visible subscription.</summary>
    public async Task<Result<SubscriptionViewModel?>> GetSubscriptionByIdAsync(EventSubscriptionId id)
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<SubscriptionViewModel?>();

        return await monitor.GetSubscriptionByIdAsync(id);
    }

    /// <summary>Reads subscription counts and health.</summary>
    public async Task<Result<SubscriptionStatistics>> GetStatisticsAsync()
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<SubscriptionStatistics>();

        return await monitor.GetStatisticsAsync();
    }

    /// <summary>Reads retained topic status.</summary>
    public async Task<Result<List<TopicSubscriptionStatus>>> GetAllTopicStatusesAsync()
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<TopicSubscriptionStatus>>();

        return monitor.GetAllTopicStatuses();
    }

    /// <summary>Reads provider registrations without constructing gateways.</summary>
    public async Task<Result<List<EventBusProviderInfo>>> GetProviderRegistrationsAsync()
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<EventBusProviderInfo>>();

        return providers.GetProviderRegistrations();
    }

    /// <summary>Opens a caller-owned change feed. Dispose it when observation ends.</summary>
    public async Task<Result<EventBusMonitorChangeFeed>> OpenChangeFeedAsync(CancellationToken cancellationToken)
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<EventBusMonitorChangeFeed>();

        return Result.Success(monitor.OpenChangeFeed(cancellationToken));
    }

    /// <summary>Activates a subscription.</summary>
    public async Task<Result> ActivateSubscriptionAsync(EventSubscriptionId id)
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await monitor.ActivateSubscriptionAsync(id);
    }

    /// <summary>Deactivates a subscription.</summary>
    public async Task<Result> DeactivateSubscriptionAsync(EventSubscriptionId id)
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await monitor.DeactivateSubscriptionAsync(id);
    }

    /// <summary>Removes a subscription.</summary>
    public async Task<Result> UnsubscribeAsync(EventSubscriptionId id)
    {
        var decision = await authorizer.AuthorizeAsync(EventBusPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await monitor.UnsubscribeAsync(id);
    }
}
