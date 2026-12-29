using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models.Internal;

namespace Monica.Core.Modularity.Models;

/// <summary>
/// Provides an immutable public view of one successfully composed module.
/// </summary>
public sealed class ModuleRuntimeSnapshot
{
    private readonly MonicaApplication _application;

    internal ModuleRuntimeSnapshot(
        MonicaApplication application,
        MonicaModule moduleInstance,
        ModuleRegistrationState registration)
    {
        _application = application;
        ModuleInstance = moduleInstance;
        RegisterInfo = registration;
        ModuleType = moduleInstance.GetType();
    }

    internal MonicaModule ModuleInstance { get; }

    /// <summary>
    /// Gets the module's provider contract for discovery, or <see langword="null"/> for a non-provider module.
    /// </summary>
    /// <remarks>Use the provider family interface to inspect metadata for this host.</remarks>
    public IModuleProvider? Provider => ModuleInstance as IModuleProvider;

    /// <summary>
    /// Gets the concrete module strategy type.
    /// </summary>
    public Type ModuleType { get; }

    /// <summary>
    /// Gets the dependency-first execution order assigned by the graph compiler.
    /// </summary>
    public int Order => RegisterInfo.Order;

    /// <summary>
    /// Gets the latest completed or active module lifecycle phase.
    /// </summary>
    public ModulePhase Phase => RegisterInfo.ModulePhase;

    /// <summary>
    /// Gets whether the module contributes to the ASP.NET Core lifecycle.
    /// </summary>
    public bool IsWebModule => RegisterInfo.ModuleSingleton.IsWebModule;

    /// <summary>
    /// Gets whether the module requires an ASP.NET Core host adapter.
    /// </summary>
    public bool RequiresWebHost => RegisterInfo.RequiresWebHost;

    /// <summary>
    /// Gets the intrinsic or feature-selected reason this module requires an ASP.NET Core host adapter.
    /// </summary>
    public string? WebHostRequirementReason => RegisterInfo.WebHostRequirementReason;

    /// <summary>
    /// Gets the diagnostic key projected from <see cref="ModuleType"/>.
    /// </summary>
    public ModuleKey ModuleKey => _application.Dependencies.ResolveModuleKey(ModuleType);

    /// <summary>
    /// Gets the aggregate serial composition duration for this module, in milliseconds.
    /// </summary>
    public long SerialPhaseDurationMs =>
        _application.Profiling.GetModuleSerialPhaseDuration(ModuleType);

    /// <summary>Checks whether a named option profile is present in this composed module without reading its values.</summary>
    public bool HasOptionProfile(string name) => RegisterInfo.TryGetProfile(name, out _);

    internal ModuleRegistrationState RegisterInfo { get; }

    /// <inheritdoc />
    public override string ToString() => $"[{ModuleKey}] {RegisterInfo}";
}
