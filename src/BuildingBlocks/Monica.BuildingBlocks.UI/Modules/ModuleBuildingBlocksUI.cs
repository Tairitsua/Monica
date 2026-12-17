using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.BuildingBlocks.UI.Localization;
using Monica.BuildingBlocks.UI.Pages;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.Services;
using Monica.UI.Shell.Models;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleBuildingBlocksUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the building-blocks UI module.
        /// </summary>
        public ModuleRegistration<ModuleBuildingBlocksUI, ModuleBuildingBlocksUIOption> AddBuildingBlocksUI(
            Action<ModuleBuildingBlocksUIOption>? action = null)
        {
            return builder.AddModule<ModuleBuildingBlocksUI, ModuleBuildingBlocksUIOption>(action);
        }
    }
}

/// <summary>
/// Building-blocks UI module.
/// </summary>
public class ModuleBuildingBlocksUI : MonicaModule<ModuleBuildingBlocksUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleBuildingBlocks>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<BuildingBlocksResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<BuildingBlocksResource>(
                    "Monica.BuildingBlocks.UI.BuildingBlocks",
                    "Pages:BuildingBlocks:Title",
                    order: 20,
                    parentId: BuiltInNavigationCategoryIds.Monitor,
                    icon: MoIcons.Workflow,
                    descriptionKey: "Pages:BuildingBlocks:Description");

                registry.AddPage<UIBuildingBlocksPage>(new()
                {
                    Title = UIRegistryText.Localized<BuildingBlocksResource>("Pages:BuildingBlocks:Overview:Title"),
                    Description = UIRegistryText.Localized<BuildingBlocksResource>("Pages:BuildingBlocks:Overview:Description"),
                    RequiredPermissions = [BuildingBlocksPermissions.View],
                    Navigation = [new(category, MoIcons.Dashboard, 0)]
                });
                registry.AddPage<UIBuildingBlocksCatalogPage>(new()
                {
                    Title = UIRegistryText.Localized<BuildingBlocksResource>("Pages:BuildingBlocks:Catalog:Title"),
                    Description = UIRegistryText.Localized<BuildingBlocksResource>("Pages:BuildingBlocks:Catalog:Description"),
                    RequiredPermissions = [BuildingBlocksPermissions.View],
                    Navigation = [new(category, MoIcons.Workflow, 10)]
                });
                registry.AddPage<UIBuildingBlocksGraphPage>(new()
                {
                    Title = UIRegistryText.Localized<BuildingBlocksResource>("Pages:BuildingBlocks:Graph:Title"),
                    Description = UIRegistryText.Localized<BuildingBlocksResource>("Pages:BuildingBlocks:Graph:Description"),
                    RequiredPermissions = [BuildingBlocksPermissions.View],
                    Navigation = [new(category, MoIcons.Network, 20)]
                });
                registry.AddPage<UIBuildingBlocksEnumsPage>(new()
                {
                    Title = UIRegistryText.Localized<BuildingBlocksResource>("Pages:EnumReference:Title"),
                    Description = UIRegistryText.Localized<BuildingBlocksResource>("Pages:EnumReference:Description"),
                    RequiredPermissions = [BuildingBlocksPermissions.View],
                    Navigation = [new(BuiltInNavigationCategoryIds.Documentation, MoIcons.Braces, 50)]
                });
            }));
    }

    public override void ConfigureServices(ModuleContext<ModuleBuildingBlocksUIOption> context)
    {
        context.Services.AddScoped<IBuildingBlocksUiDataSource, BuildingBlocksUiDataSource>();
        context.Services.AddScoped<BuildingBlocksSession>();
    }
}

/// <summary>
/// Building-blocks UI module options.
/// </summary>
public class ModuleBuildingBlocksUIOption : ModuleOptions<ModuleBuildingBlocksUI>
{
}
