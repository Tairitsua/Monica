namespace Monica.Modules;

/// <summary>Independent operational permissions for Seeder.</summary>
public static class SeederPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Seeder";
    /// <summary>Inspect seeder execution state.</summary>
    public const string View = "Seeder.View";
    /// <summary>Manually execute seeders and their prerequisites.</summary>
    public const string Execute = "Seeder.Execute";
}
