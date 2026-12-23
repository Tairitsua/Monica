using Monica.EventBus.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.UI.Shared.Components.Visual;

namespace Monica.EventBus.UI.Models;

/// <summary>
/// UI friendly subscription view model
/// </summary>
public class SubscriptionViewModel
{
    #region Identity

    /// <summary>
    /// Subscription ID
    /// </summary>
    public string SubscriptionId { get; set; } = string.Empty;

    /// <summary>
    /// Event type full name
    /// </summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>
    /// Event type short name (for display)
    /// </summary>
    public string EventTypeShortName { get; set; } = string.Empty;

    /// <summary>
    /// Topic name
    /// </summary>
    public string TopicName { get; set; } = string.Empty;

    /// <summary>
    /// Service key (for Keyed EventBus)
    /// </summary>
    public string? ServiceKey { get; set; }

    /// <summary>Gets or sets the logical consumer owner of this subscription.</summary>
    public string? WorkloadOwner { get; set; }

    /// <summary>Gets or sets the host run identifier assigned to a per-instance subscription.</summary>
    public Guid? ReceiverInstanceId { get; set; }

    /// <summary>Gets or sets whether the transport has established this subscription's receive position.</summary>
    public bool IsTransportReady { get; set; }

    #endregion

    #region Handler Information

    /// <summary>
    /// Processor type full name
    /// </summary>
    public string? HandlerType { get; set; }

    /// <summary>
    /// Processor type short name (for display)
    /// </summary>
    public string? HandlerTypeShortName { get; set; }

    /// <summary>
    /// Processor factory type name
    /// </summary>
    public string HandlerFactoryType { get; set; } = string.Empty;

    /// <summary>
    /// Whether it is an Action processor
    /// </summary>
    public bool IsActionHandler => HandlerType == null;

    #endregion

    #region Action Handler Metadata

    /// <summary>
    /// Action processor method name
    /// </summary>
    public string? ActionMethodName { get; set; }

    /// <summary>
    /// Declared type of action handler
    /// </summary>
    public string? ActionDeclaringType { get; set; }

    /// <summary>
    /// Action handler method signature
    /// </summary>
    public string? ActionMethodSignature { get; set; }

    /// <summary>
    /// Whether the method of the Action processor is a static method
    /// </summary>
    public bool? ActionIsStatic { get; set; }

    #endregion

    #region Scope & State

    /// <summary>
    /// Subscription scope
    /// </summary>
    public EventSubscriptionScope Scope { get; set; }

    /// <summary>
    /// Subscription status
    /// </summary>
    public EventSubscriptionState State { get; set; }

    /// <summary>Gets or sets the immutable automatic-work policy projected by the registry.</summary>
    public ActivationMode Activation { get; set; } = ActivationMode.Automatic;

    /// <summary>Gets whether automatic receipt can be activated without changing the startup policy.</summary>
    public bool CanActivate => Activation == ActivationMode.Automatic &&
        State is EventSubscriptionState.Pending or EventSubscriptionState.Inactive;

    /// <summary>Gets whether explicit delivery to this one local handler is allowed.</summary>
    public bool CanDeliverLocally => Activation != ActivationMode.Disabled &&
        State is EventSubscriptionState.Active or EventSubscriptionState.Held;

    /// <summary>
    /// The visual role of the registration state.
    /// </summary>
    public MoVisualRole StateRole => State switch
    {
        EventSubscriptionState.Active => MoVisualRole.Success,
        EventSubscriptionState.Pending => MoVisualRole.Warning,
        EventSubscriptionState.Inactive => MoVisualRole.Neutral,
        EventSubscriptionState.Disposed => MoVisualRole.Error,
        EventSubscriptionState.Held => MoVisualRole.Info,
        EventSubscriptionState.Disabled => MoVisualRole.Neutral,
        _ => MoVisualRole.Neutral
    };

    /// <summary>
    /// Runtime health of the underlying topic subscription, reported by the distributed provider.
    /// <see langword="null"/> for local subscriptions or before the provider reports anything.
    /// </summary>
    public TopicSubscriptionStatus? TopicStatus { get; set; }

    /// <summary>
    /// The runtime state of the underlying topic subscription, if reported.
    /// </summary>
    public TopicSubscriptionRuntimeState? TopicRuntimeState => TopicStatus?.State;

    /// <summary>
    /// Whether the status chip must display the runtime health instead of the registration state:
    /// true for distributed subscriptions registered as Active whose topic is not currently healthy.
    /// </summary>
    public bool IsRuntimeStateDisplayed =>
        Scope == EventSubscriptionScope.Distributed &&
        State == EventSubscriptionState.Active &&
        TopicStatus is { State: not TopicSubscriptionRuntimeState.Healthy };

    /// <summary>
    /// Whether the active registration's topic is recovering, blocked, or failed.
    /// A blocked partition does not prevent delivery from other partitions.
    /// </summary>
    public bool IsUnhealthy =>
        Scope == EventSubscriptionScope.Distributed &&
        State == EventSubscriptionState.Active &&
        HasDeliveryProblem(TopicStatus);

    internal static bool HasDeliveryProblem(TopicSubscriptionStatus? status) =>
        status?.State is TopicSubscriptionRuntimeState.Recovering or TopicSubscriptionRuntimeState.Blocked
            or TopicSubscriptionRuntimeState.Failed;

    /// <summary>
    /// The visual role of the reported runtime state.
    /// </summary>
    public static MoVisualRole GetRuntimeStateRole(TopicSubscriptionRuntimeState state) => state switch
    {
        TopicSubscriptionRuntimeState.Healthy => MoVisualRole.Success,
        TopicSubscriptionRuntimeState.Subscribing => MoVisualRole.Info,
        TopicSubscriptionRuntimeState.Recovering => MoVisualRole.Warning,
        TopicSubscriptionRuntimeState.Failed or TopicSubscriptionRuntimeState.Blocked => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    /// <summary>
    /// The displayed status uses the runtime role when available and the registration role otherwise.
    /// </summary>
    public MoVisualRole DisplayStateRole =>
        IsRuntimeStateDisplayed && TopicStatus is { } status ? GetRuntimeStateRole(status.State) : StateRole;

    /// <summary>
    /// The visual role of the subscription scope.
    /// </summary>
    public MoVisualRole ScopeRole => Scope == EventSubscriptionScope.Local ? MoVisualRole.Info : MoVisualRole.Secondary;

    #endregion

    #region Lifecycle

    /// <summary>
    /// creation time
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// activation time
    /// </summary>
    public DateTime? ActivatedAt { get; set; }

    /// <summary>
    /// deactivation time
    /// </summary>
    public DateTime? DeactivatedAt { get; set; }

    /// <summary>
    /// Whether to automatically discover
    /// </summary>
    public bool IsAutoDiscovered { get; set; }

    #endregion

    #region Metadata

    /// <summary>
    /// metadata
    /// </summary>
    public Dictionary<string, string> Metadata { get; set; } = new();

    #endregion

    #region Display Properties

    /// <summary>
    /// Calculates the duration represented by the current subscription lifecycle state.
    /// </summary>
    /// <returns>
    /// The active or completed duration, or <see langword="null"/> when the lifecycle has not produced a duration yet.
    /// </returns>
    public TimeSpan? GetDuration()
    {
        if (State == EventSubscriptionState.Active && ActivatedAt.HasValue)
        {
            return DateTime.UtcNow - ActivatedAt.Value;
        }

        if (State == EventSubscriptionState.Inactive && DeactivatedAt.HasValue && ActivatedAt.HasValue)
        {
            return DeactivatedAt.Value - ActivatedAt.Value;
        }

        if (State == EventSubscriptionState.Disposed && CreatedAt != default)
        {
            var endTime = DeactivatedAt ?? ActivatedAt ?? DateTime.UtcNow;
            return endTime - CreatedAt;
        }

        return null;
    }

    #endregion
}
