using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.EventBus.Services.Support;
using Monica.EventBus.Utils;

namespace Monica.EventBus.Abstractions;

/// <summary>
/// Base class for all EventBus implementations.
/// Provides common subscription management and handler triggering functionality.
/// </summary>
public abstract class EventBusBase : IEventBus
{
    /// <summary>
    /// Initializes an event bus with host-owned subscriptions, scopes, and logging.
    /// </summary>
    /// <param name="serviceScopeFactory">Creates scopes for event handlers.</param>
    /// <param name="eventHandlerInvoker">Invokes resolved event handlers.</param>
    /// <param name="subscriptionManager">Owns this host's subscription catalog.</param>
    /// <param name="logger">The host-owned logger for the concrete event bus.</param>
    /// <param name="serviceKey">An optional keyed-provider identifier.</param>
    protected EventBusBase(
        IServiceScopeFactory serviceScopeFactory,
        IEventHandlerInvoker eventHandlerInvoker,
        IEventSubscriptionRegistry subscriptionManager,
        ILogger logger,
        string? serviceKey = null)
    {
        ServiceScopeFactory = serviceScopeFactory;
        EventHandlerInvoker = eventHandlerInvoker;
        SubscriptionManager = subscriptionManager;
        ServiceKey = serviceKey;
        Logger = logger;
    }

    protected IServiceScopeFactory ServiceScopeFactory { get; }
    protected IEventHandlerInvoker EventHandlerInvoker { get; }
    protected IEventSubscriptionRegistry SubscriptionManager { get; }
    /// <summary>Gets the logger used for handler invocation and transport diagnostics.</summary>
    protected ILogger Logger { get; }
    protected string? ServiceKey { get; }

    public IEventSubscriptionRegistry Subscriptions => SubscriptionManager;

    #region Subscribe Methods

    public virtual async Task<IEventSubscription> SubscribeAsync<TEvent, THandler>(string? topicName = null)
        where TEvent : class
        where THandler : IEventHandler
    {
        var finalTopicName = topicName ?? EventNameAttribute.GetNameOrDefault(typeof(TEvent));
        var descriptor = new EventSubscriptionDescriptor
        {
            ServiceKey = ServiceKey,
            EventType = typeof(TEvent),
            TopicName = finalTopicName,
            HandlerFactory = new IocEventHandlerFactory(ServiceScopeFactory, typeof(THandler)),
            Scope = this is ILocalEventBus ? EventSubscriptionScope.Local : EventSubscriptionScope.Distributed,
            IsAutoDiscovered = false
        };
        return await SubscriptionManager.SubscribeAsync(descriptor);
    }

    public virtual async Task<IEventSubscription> SubscribeAsync<TEvent>(
        Func<TEvent, CancellationToken, Task> handler,
        string? topicName = null)
        where TEvent : class
    {
        var finalTopicName = topicName ?? EventNameAttribute.GetNameOrDefault(typeof(TEvent));

        // Extract metadata for the action-based handler.
        var metadata = DelegateMetadataExtractor.ExtractMetadata(handler);

        var descriptor = new EventSubscriptionDescriptor
        {
            ServiceKey = ServiceKey,
            EventType = typeof(TEvent),
            TopicName = finalTopicName,
            HandlerFactory = new ActionEventHandlerFactory<TEvent>(handler, ServiceScopeFactory),
            Scope = this is ILocalEventBus ? EventSubscriptionScope.Local : EventSubscriptionScope.Distributed,
            IsAutoDiscovered = false,
            Metadata = metadata
        };
        return await SubscriptionManager.SubscribeAsync(descriptor);
    }

    #endregion

    #region Publish Methods

    public virtual Task PublishAsync<TEvent>(TEvent eventData, string? topicName = null, CancellationToken cancellationToken = default)
        where TEvent : class
    {
        return PublishAsync(typeof(TEvent), eventData, topicName, cancellationToken);
    }

    public abstract Task PublishAsync(Type eventType, object eventData, string? topicName = null, CancellationToken cancellationToken = default);

    public virtual Task BulkPublishAsync<TEvent>(IEnumerable<TEvent> eventDataList, string? topicName = null, CancellationToken cancellationToken = default)
        where TEvent : class
    {
        return BulkPublishAsync(typeof(TEvent), eventDataList, topicName, cancellationToken);
    }

    public abstract Task BulkPublishAsync(Type eventType, IEnumerable<object> eventDataList, string? topicName = null, CancellationToken cancellationToken = default);

    #endregion

    #region Trigger Handlers

    public virtual Task TriggerHandlersAsync(Type eventType, object eventData, string topicName, CancellationToken cancellationToken = default)
    {
        return EventHandlerDispatcher.DispatchAsync(
            SubscriptionManager, EventHandlerInvoker, Logger, eventType, eventData,
            this is ILocalEventBus ? EventSubscriptionScope.Local : EventSubscriptionScope.Distributed,
            ServiceKey, topicName, metadata: null, requireSubscription: false, cancellationToken);
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Resolves the topic name for an event type, using custom topic if provided,
    /// otherwise falling back to EventNameAttribute.
    /// </summary>
    protected static string ResolveTopicName(Type eventType, string? topicName)
    {
        var finalTopicName = topicName ?? EventNameAttribute.GetNameOrDefault(eventType);
        return finalTopicName;
    }

    #endregion
}
