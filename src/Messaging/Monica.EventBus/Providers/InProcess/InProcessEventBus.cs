using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.EventBus.Services.Support;

namespace Monica.EventBus.Providers.InProcess;

/// <summary>Awaits subscribers in fresh scopes. A caller's transaction does not include handler writes.</summary>
/// <remarks>Use the domain event queue for same-unit-of-work changes. Durable delivery needs a single-host store.</remarks>
public sealed class InProcessEventBus(
    IServiceScopeFactory scopes,
    IEventHandlerInvoker invoker,
    IEventSubscriptionRegistry registry,
    IEventReceiveDispatcher receiver,
    ILogger<InProcessEventBus> logger,
    string? serviceKey = null)
    : EventBusBase(scopes, invoker, registry, logger, serviceKey), IEventTransport
{
    /// <inheritdoc />
    public override Task PublishAsync(Type eventType, object eventData, string? topicName = null,
        CancellationToken cancellationToken = default)
    {
        var topic = ResolveTopicName(eventType, topicName);
        var metadata = new EventDeliveryMetadata(Guid.CreateVersion7().ToString("D"), "urn:monica:in-process",
            EventNameAttribute.GetNameOrDefault(eventType), topic, ServiceKey, null, null);
        return EventHandlerDispatcher.DispatchAsync(SubscriptionManager, EventHandlerInvoker, Logger,
            eventType, eventData, ServiceKey, topic, metadata, requireSubscription: false, cancellationToken);
    }

    /// <inheritdoc />
    public override async Task BulkPublishAsync(Type eventType, IEnumerable<object> eventDataList,
        string? topicName = null, CancellationToken cancellationToken = default)
    {
        foreach (var value in eventDataList)
            await PublishAsync(eventType, value, topicName, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<EventSendResult> SendAsync(EventMessage message, CancellationToken cancellationToken)
    {
        if (message.Metadata.ServiceKey != ServiceKey)
            throw new InvalidOperationException("The prepared message targets a different bus.");
        try
        {
            await receiver.DispatchAsync(message, cancellationToken);
            return EventSendResult.Accepted;
        }
        catch (Exception error)
        {
            return EventSendResult.Failed(error);
        }
    }
}
