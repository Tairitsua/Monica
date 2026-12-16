using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Profiling.UI.Localization;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Profiling.UI.Pages;
using Monica.Profiling.UI.UIMemoryAnalysis.State;
using Monica.UI.Icons;
using Monica.UI.Shell.Models;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the memory analysis UI module.
/// </summary>
public static class ModuleMemoryAnalysisUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the current-process memory and GC snapshot page to the Console surface.
        /// The page reads a snapshot when opened or refreshed.
        /// </summary>
        public ModuleRegistration<ModuleMemoryAnalysisUI, ModuleMemoryAnalysisUIOption> AddMemoryAnalysisUI(
            Action<ModuleMemoryAnalysisUIOption>? action = null)
        {
            return builder.AddModule<ModuleMemoryAnalysisUI, ModuleMemoryAnalysisUIOption>(action);
        }
    }
}

/// <summary>
/// Registers the read-only memory analysis page and its snapshot dependency.
/// </summary>
public class ModuleMemoryAnalysisUI : MonicaModule<ModuleMemoryAnalysisUIOption>, IUIModule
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
                registry.RegisterLocalizedPage<UIMemoryAnalysisPage, MemoryAnalysisResource>(
                    UIMemoryAnalysisPage.PAGE_URL,
                    "Page:Title",
                    MoIcons.Cpu,
                    BuiltInNavigationCategoryIds.Monitor,
                    addToNav: true,
                    navOrder: 60,
                    descriptionKey: "Page:Description",
                    requiredPermission: MemoryAnalysisPermissions.View)));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleMemoryAnalysisUIOption> context)
    {
        context.Services.AddTransient(services => new MemoryAnalysisPageState(
            services.GetRequiredService<MemoryDiagnosticsFacade>().GetCurrentSnapshotAsync));
    }
}

/// <summary>
/// Common module configuration for the memory analysis page.
/// </summary>
public class ModuleMemoryAnalysisUIOption : ModuleOptions<ModuleMemoryAnalysisUI>
{
}
