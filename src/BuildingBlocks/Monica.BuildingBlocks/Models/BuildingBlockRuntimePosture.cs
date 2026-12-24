using System.Text.Json.Serialization;

namespace Monica.BuildingBlocks.Models;

/// <summary>Identifies the structural owner of a catalog record.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BuildingBlockStructuralTier
{
    /// <summary>Implementation assembly declared by an application role.</summary>
    Role,
    /// <summary>Core assembly declared by an application domain.</summary>
    DomainCore,
    /// <summary>Shared library outside domain and role implementation assemblies.</summary>
    Platform,
    /// <summary>Application composition assembly.</summary>
    Host
}

/// <summary>Assembly ownership determined from the application manifest and host assembly.</summary>
/// <param name="Tier">Structural ownership tier.</param>
/// <param name="AssemblyName">Simple name of the assembly containing the catalog type.</param>
/// <param name="DomainId">Declared domain of a role or domain core.</param>
/// <param name="RoleId">The role owning this implementation assembly.</param>
/// <param name="BackgroundRoleId">The domain's execution role for role-bound work.</param>
/// <param name="PublishedDomainId">The owning domain of a known published operation contract.</param>
public sealed record BuildingBlockStructuralOwnership(
    BuildingBlockStructuralTier Tier, string AssemblyName, string? DomainId = null, string? RoleId = null,
    string? BackgroundRoleId = null, string? PublishedDomainId = null);

/// <summary>Describes a block's operating posture on the serving instance.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BuildingBlockRuntimeStatus
{
    /// <summary>The serving host did not supply applicable application role evidence.</summary>
    NotApplicable,
    /// <summary>The resource is still initializing.</summary>
    Initializing,
    /// <summary>The local resource reports healthy.</summary>
    Healthy,
    /// <summary>The local resource is running with degraded health.</summary>
    Degraded,
    /// <summary>One or more local instances report unhealthy.</summary>
    Unhealthy,
    /// <summary>No current facts were supplied for this assigned block.</summary>
    Unobserved,
    /// <summary>The executable does not run the role or operation on this instance.</summary>
    Inactive,
    /// <summary>The block is loaded as shared code without an execution role.</summary>
    Shared,
    /// <summary>The block belongs to the host composition.</summary>
    HostActive
}

/// <summary>Joins a catalog record with a single observation of placement and resource health.</summary>
/// <param name="Status">Current-instance posture, never inferred remote health.</param>
/// <param name="IsLocallyAvailable">Whether the executable includes the implementation or, for a published operation, its handler.</param>
/// <param name="RequiredRole">The role required by the published request.</param>
/// <param name="EffectiveRoleId">The role used for placement or health evidence.</param>
/// <param name="AssignedAppId">Logical owner of the effective role, when known.</param>
/// <param name="FaultSummary">The safe reason supplied by an affected resource, when available.</param>
/// <param name="IsPassiveDomainCore">Whether the block is shared domain core code without an execution role.</param>
public sealed record BuildingBlockRuntimePosture(
    BuildingBlockRuntimeStatus Status, bool IsLocallyAvailable, string? RequiredRole = null,
    string? EffectiveRoleId = null, string? AssignedAppId = null,
    string? FaultSummary = null, bool IsPassiveDomainCore = false)
{
    /// <summary>Gets whether this observation places the block in active service on the serving host.</summary>
    public bool IsWorkingInCurrentHost => IsLocallyAvailable && Status is BuildingBlockRuntimeStatus.Healthy
        or BuildingBlockRuntimeStatus.Degraded or BuildingBlockRuntimeStatus.Shared or BuildingBlockRuntimeStatus.HostActive;
}

/// <summary>Default routing inferred from published application dependency evidence.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BuildingBlockInvocationRoute
{
    /// <summary>Calls a handler in the same role or structural scope.</summary>
    Local,
    /// <summary>Uses a local handler across ownership boundaries under the local-first rule.</summary>
    LocalFirst,
    /// <summary>Uses the locally active required role on this host.</summary>
    LocalActiveOwner,
    /// <summary>Requires a role assigned to a peer application.</summary>
    RemoteActiveOwner,
    /// <summary>The executable omits the operation's local handler.</summary>
    RemoteArtifact
}

/// <summary>Default placement verdict for a published call between building blocks.</summary>
/// <param name="Route">The default route before application invocation authority overrides.</param>
/// <param name="OperationId">Published operation identity.</param>
/// <param name="RequiredRole">The role required by the request, when declared.</param>
/// <param name="TargetAppId">Logical destination application.</param>
/// <param name="RiskStatus">Observed state of the local target implementation, when available.</param>
public sealed record BuildingBlockInvocation(
    BuildingBlockInvocationRoute Route, string OperationId, string? RequiredRole, string TargetAppId,
    BuildingBlockRuntimeStatus? RiskStatus = null);
