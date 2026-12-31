namespace Monica.ServiceDiscovery.Models;

/// <summary>
/// Detaches discovery evidence from mutable provider and refresh objects.
/// Copies preserve timestamps and heartbeat-reported leadership; they do not infer health or lease ownership.
/// </summary>
public static class ServiceDiscoverySnapshot
{
    /// <summary>Copies a registration, including independently owned metadata, membership and diagnostic collections.</summary>
    public static InstanceState Copy(InstanceState source) => new()
    {
        AppId = source.AppId, InstanceId = source.InstanceId, AppName = source.AppName,
        ProjectName = source.ProjectName,
        DomainNames = source.DomainNames.ToList(), RoleIds = source.RoleIds.ToList(),
        Status = source.Status, IsLeader = source.IsLeader, BuildTime = source.BuildTime,
        AssemblyVersion = source.AssemblyVersion, ReleaseVersion = source.ReleaseVersion,
        RegistrationTime = source.RegistrationTime, LastHeartbeatTime = source.LastHeartbeatTime,
        Diagnostics = source.Diagnostics is { } evidence ? evidence with
        {
            IncludedRoles = evidence.IncludedRoles?.ToArray(),
            RoleHealth = evidence.RoleHealth?.ToArray()
        } : null,
        Metadata = new Dictionary<string, string>(source.Metadata, source.Metadata.Comparer)
    };
}
