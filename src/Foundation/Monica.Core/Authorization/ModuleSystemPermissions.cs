namespace Monica.Modules;

/// <summary>Independent operational permissions for ModuleSystem.</summary>
public static class ModuleSystemPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ModuleSystem";

    /// <summary>Read dependency topology and permission metadata without diagnostic details or policy sources.</summary>
    public const string ViewCatalog = "ModuleSystem.ViewCatalog";

    /// <summary>Inspect module diagnostics, option evidence and exports.</summary>
    public const string View = "ModuleSystem.View";
}
