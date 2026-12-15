namespace Monica.Modules;

/// <summary>Operational permissions for BuildingBlocks.</summary>
public static class BuildingBlocksPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "BuildingBlocks";

    /// <summary>Inspect the building block catalog, dependencies and enum metadata.</summary>
    public const string View = "BuildingBlocks.View";
}
