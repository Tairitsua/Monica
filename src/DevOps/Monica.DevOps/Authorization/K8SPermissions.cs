namespace Monica.Modules;

/// <summary>Independent operational permissions for K8S.</summary>
public static class K8SPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "K8S";
    /// <summary>Inspect cluster resources, configuration and operation previews.</summary>
    public const string View = "K8S.View";
    /// <summary>Change cluster connection settings.</summary>
    public const string ManageConfig = "K8S.ManageConfig";
    /// <summary>Restart or scale cluster workloads.</summary>
    public const string Operate = "K8S.Operate";
}
