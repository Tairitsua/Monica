namespace Monica.Modules;

/// <summary>Independent operational permissions for Git.</summary>
public static class GitPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Git";
    /// <summary>Inspect repositories, working copies and synchronization history.</summary>
    public const string View = "Git.View";
    /// <summary>Synchronize configured working copies.</summary>
    public const string Sync = "Git.Sync";
    /// <summary>Remove a local working copy.</summary>
    public const string Delete = "Git.Delete";
    /// <summary>Inspect credentials, resolvers and credential references.</summary>
    public const string ManageCredentials = "Git.ManageCredentials";
}
