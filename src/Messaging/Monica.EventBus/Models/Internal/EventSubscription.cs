using Monica.EventBus.Abstractions;
using Monica.Core.ObservableInstance.Models;
using Monica.EventBus.Abstractions.Handlers;
using Monica.Core.TypeDiscovery.Abstractions;

namespace Monica.EventBus.Models.Internal;

/// <summary>
/// Concrete subscription implementation with lifecycle management.
/// </summary>
internal class EventSubscription(EventSubscriptionDescriptor descriptor, ActivationMode activation = ActivationMode.Automatic,
    Guid? receiverInstanceId = null, string? roleId = null,
    EventTransportLocality locality = EventTransportLocality.CrossHost) : IEventSubscription
{
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private volatile EventSubscriptionState _state = activation switch
    {
        ActivationMode.Manual => EventSubscriptionState.Held,
        ActivationMode.Disabled => EventSubscriptionState.Disabled,
        _ => EventSubscriptionState.Pending
    };

    public ActivationMode Activation => activation;

    internal static bool HasDeliveryState(IEventSubscription subscription, bool allowHeld)
    {
        var state = subscription.State;
        return state == EventSubscriptionState.Active || allowHeld && state == EventSubscriptionState.Held;
    }

    #region Identity

    public EventSubscriptionId Id { get; } = EventSubscriptionId.NewId();
    public string? ServiceKey { get; } = descriptor.ServiceKey;
    internal volatile TransportStatus? Transport;
    public bool IsTransportReady => State == EventSubscriptionState.Active && Transport?.State == TopicSubscriptionRuntimeState.Healthy;
    internal sealed record TransportStatus(TopicSubscriptionRuntimeState State, string Message, DateTime ChangedAt);

    internal RuntimeResource Capture()
    {
        var state = State;
        var transport = state == EventSubscriptionState.Active ? Transport : null;
        var health = transport?.State switch
        {
            TopicSubscriptionRuntimeState.Healthy => RuntimeResourceHealth.Healthy,
            TopicSubscriptionRuntimeState.Subscribing => RuntimeResourceHealth.Initializing,
            TopicSubscriptionRuntimeState.Recovering => RuntimeResourceHealth.Degraded,
            TopicSubscriptionRuntimeState.Failed or TopicSubscriptionRuntimeState.Blocked => RuntimeResourceHealth.Unhealthy,
            _ => RuntimeResourceHealth.Unknown
        };
        var id = Id.ToString();
        var type = HandlerType ?? EventType;
        var changed = transport?.ChangedAt ?? (state == EventSubscriptionState.Active ? ActivatedAt : DeactivatedAt) ?? CreatedAt;
        return new RuntimeResource(id, id, $"{TopicName} · {type.Name}", type, "EventBus", roleId,
            transport?.State.ToString() ?? state.ToString(), health, CreatedAt, changed,
            transport?.Message, ServiceKey) { Kind = "EventSubscription" };
    }

    public Guid? ReceiverInstanceId { get; } = receiverInstanceId;
    public string? WorkloadOwner { get; } = descriptor.WorkloadOwner;
    public Type EventType { get; } = descriptor.EventType;
    public string TopicName { get; } = descriptor.TopicName;

    #endregion

    #region Handler Information

    public Type? HandlerType { get; } = descriptor.HandlerFactory.GetHandlerType();
    public IEventHandlerFactory HandlerFactory { get; } = descriptor.HandlerFactory;

    #endregion

    #region Scope Information

    public EventTransportLocality Locality { get; } = locality;

    #endregion

    #region Lifecycle

    public EventSubscriptionState State => _state;
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public DateTime? ActivatedAt { get; private set; }
    public DateTime? DeactivatedAt { get; private set; }
    public bool IsAutoDiscovered { get; } = descriptor.IsAutoDiscovered;

    #endregion

    #region Metadata

    public IReadOnlyDictionary<string, object> Metadata { get; } = descriptor.Metadata ?? new Dictionary<string, object>();

    public T? GetMetadata<T>(string key)
    {
        return Metadata.TryGetValue(key, out var value) && value is T typedValue
            ? typedValue
            : default;
    }

    #endregion

    #region State Transitions

    public Task ActivateAsync()
        => ActivateAsync(static _ => { }, CancellationToken.None);

    internal async Task ActivateAsync(
        Action<EventSubscription> onCommitted,
        CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Activation != ActivationMode.Automatic)
                throw new InvalidOperationException("Held or disabled subscriptions cannot attach to a transport. Use explicit test delivery for eligible held subscriptions.");
            if (_state != EventSubscriptionState.Pending && _state != EventSubscriptionState.Inactive)
            {
                throw new InvalidOperationException($"Cannot activate subscription in state {_state}");
            }

            Transport = null;
            ActivatedAt = DateTime.UtcNow;
            _state = EventSubscriptionState.Active;
            onCommitted(this);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public Task DeactivateAsync()
        => DeactivateAsync(static _ => { }, CancellationToken.None);

    internal async Task DeactivateAsync(
        Action<EventSubscription> onCommitted,
        CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state != EventSubscriptionState.Active)
            {
                throw new InvalidOperationException($"Cannot deactivate subscription in state {_state}");
            }

            DeactivatedAt = DateTime.UtcNow;
            _state = EventSubscriptionState.Inactive;
            onCommitted(this);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public Task ReactivateAsync() => ActivateAsync();

    #endregion

    public ValueTask DisposeAsync()
        => DisposeAsync(static _ => { }, CancellationToken.None);

    internal async ValueTask DisposeAsync(
        Action<EventSubscription> onCommitted,
        CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state == EventSubscriptionState.Disposed)
            {
                onCommitted(this);
                return;
            }

            if (HandlerFactory is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (HandlerFactory is IDisposable disposable)
            {
                disposable.Dispose();
            }

            _state = EventSubscriptionState.Disposed;
            onCommitted(this);
        }
        finally
        {
            _mutationGate.Release();
        }
    }
}
