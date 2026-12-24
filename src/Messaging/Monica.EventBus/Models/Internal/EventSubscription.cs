using Monica.Core.ApplicationRoles;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.Core.TypeDiscovery.Abstractions;

namespace Monica.EventBus.Models.Internal;

/// <summary>
/// Concrete subscription implementation with lifecycle management.
/// </summary>
internal class EventSubscription(EventSubscriptionDescriptor descriptor, ActivationMode activation = ActivationMode.Automatic,
    string? roleId = null, IRoleHealthStateProvider? health = null, Guid? receiverInstanceId = null,
    EventTransportLocality locality = EventTransportLocality.CrossHost) : IEventSubscription
{
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private volatile EventSubscriptionState _state = activation switch
    {
        ActivationMode.Manual => EventSubscriptionState.Held,
        ActivationMode.Disabled => EventSubscriptionState.Disabled,
        _ => EventSubscriptionState.Pending
    };

    internal string? RoleId { get; } = roleId;
    private readonly RoleWorkAdmission? _deliveryAdmission = roleId is null ? null : new();
    internal bool IsQuarantined => RoleId is not null && health?.IsRoleFaulted(RoleId) == true;
    public ActivationMode Activation => IsQuarantined ? ActivationMode.Disabled : activation;

    // The registered lifecycle state also governs admitted handlers while new work is being refused.
    internal static bool HasDeliveryState(IEventSubscription subscription, bool allowHeld)
    {
        var state = subscription is EventSubscription owned ? owned._state : subscription.State;
        return state == EventSubscriptionState.Active || allowHeld && state == EventSubscriptionState.Held;
    }

    internal static void EnsureRoleAvailable(IEventSubscription subscription)
    {
        if (subscription is EventSubscription { IsQuarantined: true } owned)
            throw new RoleUnavailableException(owned.RoleId!);
    }

    internal IDisposable? AdmitDelivery()
    {
        if (_deliveryAdmission is null) return null;
        if (!IsQuarantined && _deliveryAdmission.TryEnter() is { } lease) return lease;
        throw new RoleUnavailableException(RoleId!);
    }

    internal Task DrainDeliveriesAsync() => _deliveryAdmission?.CloseAndDrainAsync() ?? Task.CompletedTask;

    #region Identity

    public EventSubscriptionId Id { get; } = EventSubscriptionId.NewId();
    public string? ServiceKey { get; } = descriptor.ServiceKey;
    private volatile bool _transportReady;
    public bool IsTransportReady => State == EventSubscriptionState.Active && _transportReady;
    internal void SetTransportReady(bool ready) => _transportReady = ready;

    public Guid? ReceiverInstanceId { get; } = receiverInstanceId;
    public string? WorkloadOwner { get; } = descriptor.WorkloadOwner;
    public Type EventType { get; } = descriptor.EventType;
    public string TopicName { get; } = descriptor.TopicName;

    #endregion

    #region Handler Information

    public Type? HandlerType => descriptor.HandlerFactory.GetHandlerType();
    public IEventHandlerFactory HandlerFactory { get; } = descriptor.HandlerFactory;

    #endregion

    #region Scope Information

    public EventTransportLocality Locality { get; } = locality;

    #endregion

    #region Lifecycle

    public EventSubscriptionState State => _state != EventSubscriptionState.Disposed && IsQuarantined
        ? EventSubscriptionState.Disabled : _state;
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
        CancellationToken cancellationToken, bool creating = false)
    {
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (creating && IsQuarantined)
            {
                onCommitted(this);
                return;
            }
            if (Activation != ActivationMode.Automatic)
                throw new InvalidOperationException("Held or disabled subscriptions cannot attach to a transport. Use explicit test delivery for eligible held subscriptions.");
            if (_state != EventSubscriptionState.Pending && _state != EventSubscriptionState.Inactive)
            {
                throw new InvalidOperationException($"Cannot activate subscription in state {_state}");
            }

            _state = EventSubscriptionState.Active;
            ActivatedAt = DateTime.UtcNow;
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

            _state = EventSubscriptionState.Inactive;
            DeactivatedAt = DateTime.UtcNow;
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
