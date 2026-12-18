using System.Collections.Immutable;
using Monica.Core.Authorization.Models;

namespace Monica.Core.Modularity.Diagnostics.Models;

/// <summary>
/// The dependency graph and compiled permission metadata visible to catalog readers.
/// Module identities, capability flags, counts and timings are included. Host configuration,
/// diagnostic messages, option values, policy sources and runtime types are excluded.
/// </summary>
public sealed record ModuleCatalogSnapshot(
    long Revision,
    bool IsFinal,
    ModuleCompositionOutcome? Outcome,
    int ActiveModuleCount,
    int DisabledModuleCount,
    int ErrorCount,
    ImmutableArray<ModuleDiagnosticsModule> Modules,
    ModuleDiagnosticsTopology Topology,
    ImmutableArray<ModuleCatalogPermission> Permissions)
{
    internal static ModuleCatalogSnapshot Create(ModuleDiagnosticsSnapshot snapshot, IReadOnlyList<PermissionPolicySnapshot> policies)
        => new(snapshot.Revision, snapshot.IsFinal, snapshot.Outcome,
            snapshot.Summary.ActiveModuleCount, snapshot.Summary.DisabledModuleCount, snapshot.Summary.ErrorCount,
            [.. snapshot.Modules.Select(Project)], snapshot.Topology,
            [.. policies.Select(policy => new ModuleCatalogPermission(policy))]);

    // Project explicitly so future diagnostics do not pass through to the catalog by default.
    private static ModuleDiagnosticsModule Project(ModuleDiagnosticsModule module) => new()
    {
        ModuleKey = module.ModuleKey,
        TypeName = module.TypeName,
        FullTypeName = module.FullTypeName,
        AssemblyName = module.AssemblyName,
        Origin = module.Origin,
        RegistrationOrder = module.RegistrationOrder,
        Phase = module.Phase,
        IsActive = module.IsActive,
        IsUiModule = module.IsUiModule,
        IsWebModule = module.IsWebModule,
        RequiresWebHost = module.RequiresWebHost,
        DependencyDepth = module.DependencyDepth,
        DirectDependencyCount = module.DirectDependencyCount,
        DirectDependentCount = module.DirectDependentCount,
        SerialCallbackDurationMs = module.SerialCallbackDurationMs,
        StartupWorkDurationMs = module.StartupWorkDurationMs,
        ErrorCount = module.ErrorCount
    };
}

/// <summary>Describes a compiled rule without its policy name, source, handlers or resource type.</summary>
public sealed class ModuleCatalogPermission(PermissionPolicySnapshot policy)
{
    /// <summary>The declared permission name.</summary>
    public string Permission { get; } = policy.Permission;
    /// <summary>The group owning this declaration.</summary>
    public string OwnerGroup { get; } = policy.OwnerGroup;
    /// <summary>The operational or application boundary.</summary>
    public PermissionScope Scope { get; } = policy.Scope;
    /// <summary>The declared effect of the operation.</summary>
    public PermissionEffect Effect { get; } = policy.Effect;
    /// <summary>Traits used by host policy selectors.</summary>
    public PermissionTraits Traits { get; } = policy.Traits;
    /// <summary>The rule selected during composition, independent of the current caller.</summary>
    public PermissionRuleKind RuleKind { get; } = policy.RuleKind;
    /// <summary>The resource mode after applying host policy requirements.</summary>
    public PermissionResourceMode EffectiveResourceMode { get; } = policy.EffectiveResourceMode;
    /// <summary>The host-defined denial code or unconfigured reason, when applicable.</summary>
    public string? ReasonCode { get; } = policy.ReasonCode;
}
