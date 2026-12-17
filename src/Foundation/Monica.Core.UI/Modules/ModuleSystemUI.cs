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
        var category = BuiltInNavigationCategoryIds.Module;
        registry.AddPage<ModuleSystemPage>(new()
        {
            Title = UIRegistryText.Localized<ModuleSystemResource>("Sections:Overview"),
            Description = UIRegistryText.Localized<ModuleSystemResource>("Navigation:Descriptions:Overview"),
            PrimaryRoute = ModuleSystemPage.MODULE_SYSTEM_DASHBOARD_URL,
            RequiredPermissions = [ModuleSystemPermissions.View],
            Navigation =
            [
                new(category, MoIcons.Dashboard, 10),
                new(category, MoIcons.ChartLine, 20)
                {
                    Route = ModuleSystemPage.PERFORMANCE_URL,
                    Title = UIRegistryText.Localized<ModuleSystemResource>("Sections:Performance"),
                    Description = UIRegistryText.Localized<ModuleSystemResource>("Navigation:Descriptions:Performance")
                },
                new(category, MoIcons.Grid, 30)
                {
                    Route = ModuleSystemPage.MODULES_URL,
                    Title = UIRegistryText.Localized<ModuleSystemResource>("Sections:Modules"),
                    Description = UIRegistryText.Localized<ModuleSystemResource>("Navigation:Descriptions:Modules")
                },
                new(category, MoIcons.FileSearch, 50)
                {
                    Route = ModuleSystemPage.DISCOVERY_URL,
                    Title = UIRegistryText.Localized<ModuleSystemResource>("Sections:Discovery"),
                    Description = UIRegistryText.Localized<ModuleSystemResource>("Navigation:Descriptions:Discovery")
                }
            ]
        });

        registry.AddPage<ModuleSystemCatalogPage>(new()
        {
            Title = UIRegistryText.Localized<ModuleSystemResource>("Sections:Dependencies"),
            Description = UIRegistryText.Localized<ModuleSystemResource>("Navigation:Descriptions:Dependencies"),
            PrimaryRoute = ModuleSystemCatalogPage.DEPENDENCIES_URL,
            RequiredPermissions = [ModuleSystemPermissions.ViewCatalog],
            Navigation =
            [
                new(category, MoIcons.Workflow, 40),
                new(category, MoIcons.ShieldCheck, 60)
                {
                    Route = ModuleSystemCatalogPage.PERMISSIONS_URL,
                    Title = UIRegistryText.Localized<ModuleSystemResource>("Sections:Permissions"),
                    Description = UIRegistryText.Localized<ModuleSystemResource>("Navigation:Descriptions:Permissions")
                }
            ]
        });
    }
}

/// <summary>
/// Options for the module system dashboard UI module.
/// </summary>
public class ModuleSystemUIOption : ModuleOptions<ModuleSystemUI>
{
}
