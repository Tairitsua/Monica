using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Monica.Core.Modularity.Models;

namespace Monica.Core.Modularity.Diagnostics.Models;

/// <summary>How a declaration brings a module into the host composition.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModuleIntroductionKind>))]
public enum ModuleIntroductionKind
{
    /// <summary>The host declared the module directly.</summary>
    HostRoot,
    /// <summary>Another module declared a hard dependency.</summary>
    Require,
    /// <summary>Another module selected a companion without adding an ordering edge.</summary>
    Include
}

/// <summary>The first declaration, with a null source for a host root.</summary>
public sealed record ModuleFirstIntroduction(ModuleIntroductionKind Kind, string? SourceModuleId);

/// <summary>One module on a root-to-target path, labeled by its incoming declaration.</summary>
public sealed record ModuleInclusionStep(ModuleIntroductionKind Kind, string ModuleId);

/// <summary>One disabled module and its own recorded reason, in dependent-to-dependency order.</summary>
public sealed record ModuleDisableChainStep(string ModuleId, string Reason);

/// <summary>Identifies a configuration callback without retaining the callback or its option values.</summary>
/// <param name="ConfiguredByModuleId">The declaring module, or null for a direct host contribution.</param>
/// <param name="RegistrationOwnerTypeName">The captured application registration owner, when present.</param>
/// <param name="ProfileName">The named profile, or null for default options.</param>
/// <param name="ApplicationOrder">Zero-based position across defaults followed by named profiles.</param>
/// <param name="IsHostContribution">True for direct host configuration, independently of registration ownership.</param>
public sealed record ModuleOptionContribution(
    string? ConfiguredByModuleId,
    string? RegistrationOwnerTypeName,
    string? ProfileName,
    int ApplicationOrder,
    bool IsHostContribution);

/// <summary>Portable composition evidence for one module. All module references use <see cref="ModuleKey.Id"/>.</summary>
public sealed record ModuleExplanation
{
    /// <summary>The stable module identifier.</summary>
    public required string ModuleId { get; init; }
    /// <summary>The module strategy's short type name.</summary>
    public required string TypeName { get; init; }
    /// <summary>The fully qualified module strategy name.</summary>
    public required string FullTypeName { get; init; }
    /// <summary>The defining assembly's simple name.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the module's naming convention independently of how the host introduced it.</summary>
    public ModuleOrigin Origin { get; init; }
    /// <summary>Whether the module participates in the executable graph.</summary>
    public bool IsActive { get; init; }
    /// <summary>The last lifecycle phase observed for this module.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ModulePhase>))]
    public ModulePhase Phase { get; init; }
    /// <summary>Whether the host declared this module directly, even after a transitive introduction.</summary>
    public bool DeclaredAsRoot { get; init; }
    /// <summary>Owner of the first direct root declaration, if it had one.</summary>
    public string? RootRegistrationOwnerTypeName { get; init; }
    /// <summary>The declaration that first registered this module.</summary>
    public required ModuleFirstIntroduction FirstIntroduction { get; init; }
    /// <summary>One shortest path from a host root, including both endpoints.</summary>
    public ImmutableArray<ModuleInclusionStep> InclusionPath { get; init; } = [];
    /// <summary>Direct hard dependents, sorted by identifier.</summary>
    public ImmutableArray<string> RequiredBy { get; init; } = [];
    /// <summary>Direct companion includers, sorted by identifier.</summary>
    public ImmutableArray<string> IncludedBy { get; init; } = [];
    /// <summary>The local disablement reason, or null for an active module.</summary>
    public string? DisabledReason { get; init; }
    /// <summary>From this module to the directly disabled module, empty when active.</summary>
    public ImmutableArray<ModuleDisableChainStep> DisabledChain { get; init; } = [];
    /// <summary>Feature names required on this module, including requirements declared by dependents.</summary>
    public ImmutableArray<string> Required { get; init; } = [];
    /// <summary>Feature names satisfied on this module.</summary>
    public ImmutableArray<string> Satisfied { get; init; } = [];
    /// <summary>Required features without a matching satisfaction.</summary>
    public ImmutableArray<string> Missing { get; init; } = [];
    /// <summary>Contributions in finalization order. Disabled modules retain declarations without executing them.</summary>
    public ImmutableArray<ModuleOptionContribution> OptionContributions { get; init; } = [];
}
