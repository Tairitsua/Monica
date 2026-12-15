namespace Monica.Modules;

/// <summary>Operational permissions for Repository.</summary>
public static class RepositoryPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Repository";

    /// <summary>Inspect database configuration, connections, activity and migration history.</summary>
    public const string View = "Repository.View";

    /// <summary>Apply pending database migrations.</summary>
    public const string Migrate = "Repository.Migrate";
}
