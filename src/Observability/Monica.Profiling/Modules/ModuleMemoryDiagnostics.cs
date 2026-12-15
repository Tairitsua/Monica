using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Profiling.MemoryDiagnostics.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the memory diagnostics module.
/// </summary>
public static class ModuleMemoryDiagnosticsBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Enables scoped access to on-demand memory and GC snapshots for the current process.
        /// </summary>
        public ModuleRegistration<ModuleMemoryDiagnostics, ModuleMemoryDiagnosticsOption> AddMemoryDiagnostics(
            Action<ModuleMemoryDiagnosticsOption>? action = null)
        {
            return builder.AddModule<ModuleMemoryDiagnostics, ModuleMemoryDiagnosticsOption>(action);
        }
    }
}

/// <summary>
/// Registers the on-demand memory and GC snapshot service.
/// </summary>
public class ModuleMemoryDiagnostics : MonicaModule<ModuleMemoryDiagnosticsOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(MemoryAnalysisPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(MemoryAnalysisPermissions.View, PermissionTraits.Sensitive);
            }, typeof(ModuleMemoryDiagnostics)));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleMemoryDiagnosticsOption> context)
    {
        var services = context.Services;
        services.AddSingleton<MemoryDiagnosticsService>();
        services.AddScoped(sp => new MemoryDiagnosticsFacade(
            sp.GetRequiredService<IPermissionAuthorizer>(),
            sp.GetRequiredService<MemoryDiagnosticsService>(),
            sp.GetRequiredService<ILogger<MemoryDiagnosticsFacade>>()));
    }
}

/// <summary>
/// Configuration options for the memory diagnostics module.
/// </summary>
public class ModuleMemoryDiagnosticsOption : ModuleOptions<ModuleMemoryDiagnostics>
{
}
