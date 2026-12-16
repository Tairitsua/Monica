using Microsoft.AspNetCore.Components;
using Monica.UI.Icons;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Monica.Core.UI.UIModuleSystem.State;
using MudBlazor;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleSystemUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the module system dashboard UI module.
        /// </summary>
        public ModuleRegistration<ModuleSystemUI, ModuleSystemUIOption> AddModuleSystemUI(
            Action<ModuleSystemUIOption>? action = null)
        {
            return builder.AddModule<ModuleSystemUI, ModuleSystemUIOption>(action);
        }
    }
}

/// <summary>
/// Module system dashboard UI module.
/// </summary>
public class ModuleSystemUI : MonicaModule<ModuleSystemUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleSystem>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<ModuleSystemResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(RegisterNavigation));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleSystemUIOption> context)
    {
        context.Services.AddScoped<ModuleSystemWorkbenchSessionFactory>();
    }

    private static void RegisterNavigation(INavigationRegistryBuilder registry)
    {
        registry.RegisterLocalizedPage<ModuleSystemPage, ModuleSystemResource>(
            ModuleSystemPage.MODULE_SYSTEM_DASHBOARD_URL,
            "Sections:Overview",
            MoIcons.Dashboard,
            BuiltInNavigationCategoryIds.Module,
            addToNav: true,
            navOrder: 10,
            requiredPermission: ModuleSystemPermissions.View,
            descriptionKey: "Navigation:Descriptions:Overview");
        RegisterSection<ModuleSystemPage>("overview", "Sections:Overview", "Navigation:Descriptions:Overview", MoIcons.Dashboard, 10, addToNav: false);
        RegisterSection<ModuleSystemPage>("performance", "Sections:Performance", "Navigation:Descriptions:Performance", MoIcons.ChartLine, 20);
        RegisterSection<ModuleSystemPage>("modules", "Sections:Modules", "Navigation:Descriptions:Modules", MoIcons.Grid, 30);
        RegisterSection<ModuleSystemCatalogPage>("dependencies", "Sections:Dependencies", "Navigation:Descriptions:Dependencies",
            MoIcons.Workflow, 40, ModuleSystemPermissions.ViewCatalog);
        RegisterSection<ModuleSystemPage>("discovery", "Sections:Discovery", "Navigation:Descriptions:Discovery", MoIcons.FileSearch, 50);
        RegisterSection<ModuleSystemCatalogPage>("permissions", "Sections:Permissions", "Navigation:Descriptions:Permissions",
            MoIcons.ShieldCheck, 60, ModuleSystemPermissions.ViewCatalog);

        void RegisterSection<TPage>(string segment, string labelKey, string descriptionKey, string icon, int order,
            string permission = ModuleSystemPermissions.View, bool addToNav = true) where TPage : ComponentBase
        {
            registry.RegisterLocalizedPage<TPage, ModuleSystemResource>(
                $"{ModuleSystemPage.MODULE_SYSTEM_DASHBOARD_URL}/{segment}",
                labelKey,
                icon,
                BuiltInNavigationCategoryIds.Module,
                addToNav,
                order,
                requiredPermission: permission,
                descriptionKey: descriptionKey);
        }
    }
}

/// <summary>
/// Options for the module system dashboard UI module.
/// </summary>
public class ModuleSystemUIOption : ModuleOptions<ModuleSystemUI>
{
}
