namespace Monica.Modules;

/// <summary>Independent operational permissions for Configuration.</summary>
public static class ConfigurationPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Configuration";
    /// <summary>Inspect definitions, non-sensitive state, validation, history, versions and storage.</summary>
    public const string View = "Configuration.View";
    /// <summary>Read raw configuration, debug output, source file paths and contents, and protected values.</summary>
    public const string ViewSensitive = "Configuration.ViewSensitive";
    /// <summary>Reload runtime configuration locally or broadcast a reload.</summary>
    public const string Reload = "Configuration.Reload";
    /// <summary>Apply configuration changes and roll back history or versions.</summary>
    public const string Edit = "Configuration.Edit";
    /// <summary>Permanently purge managed definitions or delete stored versions.</summary>
    public const string Purge = "Configuration.Purge";
}
