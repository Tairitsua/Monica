using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.EventBus.UI.UIEventBus.Models;

/// <summary>
/// Subscribe to change view model
/// </summary>
public class SubscriptionChangeViewModel
{
    internal string ObservationId { get; init; } = string.Empty;
    internal EventBusProviderKind? ReportedProvider { get; init; }

    /// <summary>
    /// Change type
    /// </summary>
    public EventSubscriptionChangeType ChangeType { get; set; }

    /// <summary>
    /// The visual role of the change type.
    /// </summary>
    public MoVisualRole ChangeTypeRole => ChangeType switch
    {
        EventSubscriptionChangeType.Added => MoVisualRole.Success,
        EventSubscriptionChangeType.Activated => MoVisualRole.Info,
        EventSubscriptionChangeType.Deactivated => MoVisualRole.Warning,
        EventSubscriptionChangeType.Removed => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    /// <summary>
    /// Icon corresponding to the change type
    /// </summary>
    public string ChangeTypeIcon => ChangeType switch
    {
        EventSubscriptionChangeType.Added => MoIcons.AddCircle,
        EventSubscriptionChangeType.Activated => MoIcons.PlayCircle,
        EventSubscriptionChangeType.Deactivated => MoIcons.PauseCircle,
        EventSubscriptionChangeType.Removed => MoIcons.MinusCircle,
        _ => MoIcons.Circle
    };

    /// <summary>
    /// Related subscriptions
    /// </summary>
    public SubscriptionViewModel Subscription { get; set; } = new();

    /// <summary>
    /// Change timestamp
    /// </summary>
    public DateTime Timestamp { get; set; }

}
