using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.DevOps.UI.FileOps.Pages;
using Monica.DevOps.UI.FileOps.State;
using Monica.DevOps.UI.FileOps.Support;
using Monica.UI.Shell.Support;
using Monica.DevOps.UI.Localization;
using Monica.UI.Shell.Models;
using Monica.UI.Icons;
using MudBlazor;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>Composes the Files and runtime-policy workbench routes.</summary>
/// <remarks>Requires FileOps infrastructure, localization and the shell. The circuit-scoped session owns
/// the shared controller and drafts, while each routed page owns its native resources.</remarks>
public class ModuleFileOpsUI : MonicaModule<ModuleFileOpsUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleFileOpsUIOption> context)
    {
        context.Services.AddScoped<FileOpsNavigationState>();
    }

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleFileOps>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<FileOpsUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<FileOpsUIResource>(
                    "Monica.DevOps.FileOps", "Navigation:Category", 50,
                    parentId: BuiltInNavigationCategoryIds.Infrastructure,
                    icon: MoIcons.Folder);

                registry.RegisterLocalizedPage<UIFileOpsPage, FileOpsUIResource>(
                    UIFileOpsPage.PAGE_URL,
                    "Pages:FileOps:Title",
                    MoIcons.Folder,
                    category,
                    addToNav: true,
                    navOrder: 36,
                    requiredPermission: FileOpsPermissions.View);
                registry.RegisterLocalizedPage<UIFileOpsPolicyPage, FileOpsUIResource>(
                    UIFileOpsPolicyPage.PAGE_URL,
                    "Pages:FileOpsPolicy:Title",
                    MoIcons.Sliders,
                    category,
                    addToNav: true,
                    navOrder: 37,
                    requiredPermission: FileOpsPermissions.ManagePolicy);
            }));
    }
}

/// <summary>Registers the localized FileOps route family.</summary>
public static class ModuleFileOpsUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Adds Files and runtime-policy UI using the host's existing access configuration.</summary>
        /// <param name="action">Optional UI module configuration; omitted configuration uses module defaults.</param>
        /// <returns>The UI module registration.</returns>
        public ModuleRegistration<ModuleFileOpsUI, ModuleFileOpsUIOption> AddFileOpsUI(Action<ModuleFileOpsUIOption>? action = null)
        {
            return builder.AddModule<ModuleFileOpsUI, ModuleFileOpsUIOption>(action);
        }
    }
}

/// <summary>Configures the FileOps workbench presentation and host policy access.</summary>
public class ModuleFileOpsUIOption : ModuleOptions<ModuleFileOpsUI>
{
}
