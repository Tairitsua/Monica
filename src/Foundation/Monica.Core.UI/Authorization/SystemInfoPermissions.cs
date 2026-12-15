namespace Monica.Modules;

/// <summary>Independent operational permissions for SystemInfo.</summary>
public static class SystemInfoPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "SystemInfo";
    /// <summary>Inspect non-sensitive host runtime information.</summary>
    public const string View = "SystemInfo.View";
    /// <summary>Read machine identity, process paths and listening addresses.</summary>
    public const string ViewSensitive = "SystemInfo.ViewSensitive";
    /// <summary>Request graceful shutdown for a supervised restart.</summary>
    public const string Restart = "SystemInfo.Restart";
}
