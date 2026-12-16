using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Services.Support;

namespace Monica.EventBus.Abstractions;

/// <summary>
/// Base class for distributed (cross-process) event bus implementations.
/// Publishes events by sending them to external infrastructure.
/// Derived classes must implement the actual publishing logic.
/// </summary>
/// <param name="serviceScopeFactory">Creates scopes for event handlers.</param>
/// <param name="eventHandlerInvoker">Invokes resolved event handlers.</param>
/// <param name="subscriptionManager">Owns this host's subscription catalog.</param>
/// <param name="logger">The host-owned logger for the concrete event bus.</param>
/// <param name="serviceKey">An optional keyed-provider identifier.</param>
public abstract class DistributedEventBusBase(
    IServiceScopeFactory serviceScopeFactory,
    IEventHandlerInvoker eventHandlerInvoker,
    IEventSubscriptionRegistry subscriptionManager,
    ILogger logger,
    string? serviceKey = null)
    : EventBusBase(serviceScopeFactory, eventHandlerInvoker, subscriptionManager, logger, serviceKey),
        IDistributedEventBus
{
    // Abstract methods - derived classes implement these
}
