namespace Monica.Modules;

/// <summary>Operational permissions for DiffHighlight.</summary>
public static class DiffHighlightPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "DiffHighlight";

    /// <summary>Open the standalone text comparison workbench. Embedded comparisons belong to their caller.</summary>
    public const string View = "DiffHighlight.View";
}
