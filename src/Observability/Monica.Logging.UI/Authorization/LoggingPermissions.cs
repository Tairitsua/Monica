namespace Monica.Modules;

/// <summary>Independent operational permissions for Logging.</summary>
public static class LoggingPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Logging";
    /// <summary>Inspect live logs and list log files.</summary>
    public const string View = "Logging.View";
    /// <summary>Download raw log files or export retained and visible lines from a reader.</summary>
    public const string Download = "Logging.Download";
}
