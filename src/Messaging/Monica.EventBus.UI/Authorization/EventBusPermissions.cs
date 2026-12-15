namespace Monica.Modules;

/// <summary>Operational permissions for EventBus.</summary>
public static class EventBusPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "EventBus";

    /// <summary>Inspect providers, subscriptions, changes and statistics.</summary>
    public const string View = "EventBus.View";

    /// <summary>Change subscriptions, manage test listeners and publish test messages.</summary>
    public const string Manage = "EventBus.Manage";
}
