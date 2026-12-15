namespace Monica.Modules;

/// <summary>Operational permissions for ServiceDiscovery.</summary>
public static class ServiceDiscoveryPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ServiceDiscovery";

    /// <summary>Inspect instance metadata, endpoint addresses and election state.</summary>
    public const string View = "ServiceDiscovery.View";

    /// <summary>Release leadership or delete a leader record.</summary>
    public const string Manage = "ServiceDiscovery.Manage";
}
