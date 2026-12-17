using Monica.Core.UI.UIDependencyInjection.State;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleDependencyInjectionUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the dependency-injection diagnostics UI module.
        /// </summary>
        public ModuleRegistration<ModuleDependencyInjectionUI, ModuleDependencyInjectionUIOption> AddDependencyInjectionUI(
            Action<ModuleDependencyInjectionUIOption>? action = null)
        {
            return builder.AddModule<ModuleDependencyInjectionUI, ModuleDependencyInjectionUIOption>(action);
        }
    }
}

/// <summary>
/// Dependency-injection diagnostics UI module.
/// </summary>
public class ModuleDependencyInjectionUI : MonicaModule<ModuleDependencyInjectionUIOption>, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleDependencyInjection>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<DependencyInjectionResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<DependencyInjectionResource>(
                    "Monica.UI.DependencyInjection", "Navigation:Category", 10,
                    parentId: BuiltInNavigationCategoryIds.Infrastructure,
                    icon: MoIcons.Workflow);

                registry.AddPage<UIDependencyInjectionPage>(new()
                {
                    Title = UIRegistryText.Localized<DependencyInjectionResource>("Pages:DependencyInjection:Title"),
                    Description = UIRegistryText.Localized<DependencyInjectionResource>("Pages:DependencyInjection:Description"),
                    RequiredPermissions = [DependencyInjectionPermissions.View],
                    Navigation = [new(category, MoIcons.Workflow, 10)]
                });

                registry.AddPage<UIDependencyInjectionServicesPage>(new()
                {
                    Title = UIRegistryText.Localized<DependencyInjectionResource>("Pages:DependencyInjectionServices:Title"),
                    Description = UIRegistryText.Localized<DependencyInjectionResource>("Pages:DependencyInjectionServices:Description"),
                    RequiredPermissions = [DependencyInjectionPermissions.View],
                    Navigation = [new(category, MoIcons.ListTree, 20)]
                });
            }));
    }

    public override void ConfigureServices(ModuleContext<ModuleDependencyInjectionUIOption> context)
    {
        context.Services.AddScoped<DependencyInjectionPageSession>();
    }
}

/// <summary>
/// Options for the dependency-injection diagnostics UI module.
/// </summary>
public class ModuleDependencyInjectionUIOption : ModuleOptions<ModuleDependencyInjectionUI>
{
}
