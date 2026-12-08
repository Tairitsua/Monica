using System.Text.Json.Serialization;
using Monica.Core.ApplicationRoles;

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
    /// <summary>The role is assigned and has yet to finish initializing.</summary>
    Initializing,
    /// <summary>The assigned role reports healthy.</summary>
    Healthy,
    /// <summary>The assigned role is running with degraded health.</summary>
    Degraded,
    /// <summary>The assigned role is quarantined on the serving instance.</summary>
    Faulted,
    /// <summary>The executable does not run the role or operation on this instance.</summary>
    Inactive,
    /// <summary>The block is loaded as shared code without an execution role.</summary>
    Shared,
    /// <summary>The block belongs to the host composition.</summary>
    HostActive
}

/// <summary>Joins a catalog record with a single observation of placement and role health.</summary>
/// <param name="Status">Current-instance posture, never inferred remote health.</param>
/// <param name="IsLocallyAvailable">Whether the executable includes the implementation or, for a published operation, its handler.</param>
/// <param name="RequiredRole">The role required by the published request.</param>
/// <param name="EffectiveRoleId">The role used for placement or health evidence.</param>
/// <param name="AssignedAppId">Logical owner of the effective role, when known.</param>
/// <param name="Criticality">The effective criticality on this instance.</param>
/// <param name="FaultStage">The latest observed role fault stage, when available.</param>
/// <param name="FaultSummary">The latest safe role fault summary, when available.</param>
/// <param name="IsPassiveDomainCore">Whether the block is shared domain core code without an execution role.</param>
public sealed record BuildingBlockRuntimePosture(
    BuildingBlockRuntimeStatus Status, bool IsLocallyAvailable, string? RequiredRole = null,
    string? EffectiveRoleId = null, string? AssignedAppId = null, RoleCriticality? Criticality = null,
    RoleFaultStage? FaultStage = null, string? FaultSummary = null, bool IsPassiveDomainCore = false)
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
    /// <summary>Uses the locally active required role and is subject to its health.</summary>
    LocalRunOnRole,
    /// <summary>Requires a role assigned to a peer application.</summary>
    RemoteRunOnRole,
    /// <summary>The executable omits the operation's local handler.</summary>
    RemoteArtifact
}

/// <summary>Default placement verdict for a published call between building blocks.</summary>
/// <param name="Route">The default route before application invocation authority overrides.</param>
/// <param name="RequestKey">Full CLR identity of the published request.</param>
/// <param name="RequiredRole">The role required by the request, when declared.</param>
/// <param name="TargetAppId">Logical destination application.</param>
/// <param name="RiskStatus">Observed health when the request terminates at an assigned local role.</param>
public sealed record BuildingBlockInvocation(
    BuildingBlockInvocationRoute Route, string RequestKey, string? RequiredRole, string TargetAppId,
    BuildingBlockRuntimeStatus? RiskStatus = null);
