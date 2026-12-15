namespace Monica.Modules;

/// <summary>Operational permissions for SignalR.</summary>
public static class SignalRPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "SignalR";

    /// <summary>Inspect diagnostic hub, connection and delivery information.</summary>
    public const string View = "SignalR.View";

    /// <summary>Send a diagnostic callback to a connected client.</summary>
    public const string Send = "SignalR.Send";

    /// <summary>Mint a signed credential for a random diagnostic user when the host enables it.</summary>
    public const string IssueTestToken = "SignalR.IssueTestToken";
}
