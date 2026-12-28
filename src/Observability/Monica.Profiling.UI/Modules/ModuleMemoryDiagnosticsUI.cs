using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Profiling.UI.Localization;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Profiling.UI.Pages;
using Monica.Profiling.UI.MemoryDiagnostics.State;
using Monica.UI.Icons;
using Monica.UI.Routing;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the memory analysis UI module.
/// </summary>
public static class ModuleMemoryDiagnosticsUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the current-process memory and GC snapshot page to the Console surface.
        /// The page reads a snapshot when opened or refreshed.
        /// </summary>
        public ModuleRegistration<ModuleMemoryDiagnosticsUI, ModuleMemoryDiagnosticsUIOption> AddMemoryDiagnosticsUI(
            Action<ModuleMemoryDiagnosticsUIOption>? action = null)
        {
            return builder.AddModule<ModuleMemoryDiagnosticsUI, ModuleMemoryDiagnosticsUIOption>(action);
        }
    }
}

/// <summary>
/// Registers the read-only memory analysis page and its snapshot dependency.
/// </summary>
public class ModuleMemoryDiagnosticsUI : MonicaModule<ModuleMemoryDiagnosticsUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleMemoryDiagnostics>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(static option =>
        {
            option.AddResource<ProfilingResource>();
            option.AddResource<MemoryAnalysisResource>();
        });
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
                registry.AddPage<MemoryDiagnosticsPage>(new()
                {
                    Title = UIRegistryText.Localized<MemoryAnalysisResource>("Page:Title"),
                    Description = UIRegistryText.Localized<MemoryAnalysisResource>("Page:Description"),
                    RequiredPermissions = [MemoryAnalysisPermissions.View],
                    Navigation = [new(BuiltInNavigationCategoryIds.Diagnostics, MoIcons.Cpu, 40)]
                })));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleMemoryDiagnosticsUIOption> context)
    {
        context.Services.AddTransient(services => new MemoryAnalysisPageState(
            services.GetRequiredService<MemoryDiagnosticsFacade>().GetCurrentSnapshotAsync));
    }
}

/// <summary>
/// Common module configuration for the memory analysis page.
/// </summary>
public class ModuleMemoryDiagnosticsUIOption : ModuleOptions<ModuleMemoryDiagnosticsUI>
{
}
