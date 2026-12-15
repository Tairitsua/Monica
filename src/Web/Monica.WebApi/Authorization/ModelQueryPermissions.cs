namespace Monica.Modules;

/// <summary>Independent operational permissions for ModelQuery.</summary>
public static class ModelQueryPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ModelQuery";
    /// <summary>Inspect host model snapshots.</summary>
    public const string View = "ModelQuery.View";
}
