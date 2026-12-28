using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Annotations;
using Monica.EventBus.Services;
using Monica.EventBus.Services.Support;
using Monica.EventBus.Models;
using System.Collections.Concurrent;

namespace Monica.Testing.Doubles;

/// <summary>Records ordinary publications and accepted transport messages separately.</summary>
public sealed class RecordingEventBus(
    IServiceScopeFactory scopes,
    IEventHandlerInvoker invoker,
    IEventSubscriptionRegistry subscriptions,
    ILogger<RecordingEventBus> logger)
    : EventBusBase(scopes, invoker, subscriptions, logger), IEventTransport
{
    private readonly ConcurrentQueue<RecordedEvent> _events = new();
    private readonly ConcurrentQueue<EventMessage> _messages = new();

    /// <summary>Optional test hook for immediate publication after recording and before dispatch.</summary>
    /// <remarks>Set before starting the operation to simulate provider failures or cancellation.
    /// It does not run for prepared Outbox sends.</remarks>
    public Func<RecordedEvent, CancellationToken, Task>? OnPublishAsync { get; set; }

    /// <summary>Gets all recorded publish operations.</summary>
    public IReadOnlyList<RecordedEvent> Events => _events.ToArray();

    /// <summary>Gets prepared messages accepted by the recording transport.</summary>
    public IReadOnlyList<EventMessage> Messages => _messages.ToArray();

    /// <inheritdoc />
    public Task<EventSendResult> SendAsync(EventMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _messages.Enqueue(message);
        return Task.FromResult(EventSendResult.Accepted);
    }

    /// <summary>
    /// Gets recorded events assignable to <typeparamref name="TEvent"/>.
    /// </summary>
    public IReadOnlyList<TEvent> Recorded<TEvent>()
        where TEvent : class
    {
        return Events.Select(static recorded => recorded.EventData).OfType<TEvent>().ToList();
    }

    /// <inheritdoc />
    public override async Task PublishAsync(Type eventType, object eventData, string? topicName = null,
        CancellationToken cancellationToken = default)
    {
        var topic = ResolveTopicName(eventType, topicName);
        var publication = new RecordedEvent(eventType, eventData, topic);
        _events.Enqueue(publication);
        if (OnPublishAsync is { } observe) await observe(publication, cancellationToken);
        await TriggerHandlersAsync(eventType, eventData, topic, cancellationToken);
    }

    /// <inheritdoc />
    public override async Task BulkPublishAsync(Type eventType, IEnumerable<object> eventDataList,
        string? topicName = null, CancellationToken cancellationToken = default)
    {
        foreach (var value in eventDataList)
            await PublishAsync(eventType, value, topicName, cancellationToken);
    }
}

/// <summary>
/// Captures a single event bus publish operation.
/// </summary>
/// <param name="EventType">The published event runtime type.</param>
/// <param name="EventData">The published event payload.</param>
/// <param name="TopicName">The resolved topic name.</param>
public sealed record RecordedEvent(Type EventType, object EventData, string TopicName);
