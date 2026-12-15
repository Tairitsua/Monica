namespace Monica.Modules;

/// <summary>Operational permissions for StateStore.</summary>
public static class StateStorePermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "StateStore";

    /// <summary>Inspect providers, keys and stored values.</summary>
    public const string View = "StateStore.View";

    /// <summary>Create or update individual keys.</summary>
    public const string Write = "StateStore.Write";

    /// <summary>Delete one or more keys.</summary>
    public const string Delete = "StateStore.Delete";
}
