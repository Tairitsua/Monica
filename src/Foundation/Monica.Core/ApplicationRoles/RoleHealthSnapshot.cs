namespace Monica.Core.ApplicationRoles;

/// <summary>Current local resource health. Inactive describes deployment and Unobserved means no known health.</summary>
public enum RoleHealthStatus { Inactive, Unobserved, Healthy, Initializing, Degraded, Unhealthy }

/// <summary>Placement and current coverage of one role. ObservedCount excludes resources with unknown health.</summary>
public sealed record RoleHealthEntrySnapshot(string RoleId, string DomainId, string WorkloadOwner, string AssignedAppId,
    RoleHealthStatus Status, int ResourceCount, int ObservedCount)
{
    /// <summary>Whether this instance is assigned this role.</summary>
    public bool IsActiveOnCurrentHost => Status != RoleHealthStatus.Inactive;
}

/// <summary>Instance-level evidence. Remote placements carry no inferred remote health.</summary>
public sealed record RoleHealthSnapshot(string AppId, string AppName, string? DeploymentScope,
    IReadOnlyList<RoleHealthEntrySnapshot> Roles)
{
    /// <summary>Number of declared application placements, including those with no roles.</summary>
    public int ApplicationCount { get; init; }
}

/// <summary>Reads module-owned summaries without probing resources or changing admission.</summary>
public interface IRoleHealthStateProvider
{
    /// <summary>Captures all catalog roles with current local resource coverage.</summary>
    RoleHealthSnapshot GetSnapshot();
}
