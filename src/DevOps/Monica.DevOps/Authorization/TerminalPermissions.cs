namespace Monica.Modules;

/// <summary>Independent operational permissions for Terminal.</summary>
public static class TerminalPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Terminal";
    /// <summary>Access interactive host shell sessions, commands and output.</summary>
    public const string Execute = "Terminal.Execute";
}
