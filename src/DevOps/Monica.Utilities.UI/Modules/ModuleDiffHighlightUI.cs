using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.UI.Icons;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Utilities.UI.Localization;
using Monica.Utilities.UI.Pages;
using Monica.UI.Shell.Models;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleDiffHighlightUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the text comparison page.
        /// </summary>
        public ModuleRegistration<ModuleDiffHighlightUI, ModuleDiffHighlightUIOption> AddDiffHighlightUI(
            Action<ModuleDiffHighlightUIOption>? action = null)
        {
            return builder.AddModule<ModuleDiffHighlightUI, ModuleDiffHighlightUIOption>(action);
        }
    }
}

/// <summary>
/// Registers the text comparison workbench.
/// </summary>
public class ModuleDiffHighlightUI : MonicaModule<ModuleDiffHighlightUIOption>, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(DiffHighlightPermissions.Group, PermissionScope.Operational,
                permissions => permissions.Read(DiffHighlightPermissions.View), typeof(ModuleDiffHighlightUI)));
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<DiffHighlightResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<DiffHighlightResource>(
                    "Monica.UI.TextDiff", "Navigation:Category", 50,
                    parentId: BuiltInNavigationCategoryIds.Debug,
                    icon: MoIcons.Columns);

                registry.AddPage<DiffHighlightPage>(new()
                {
                    Title = UIRegistryText.Localized<DiffHighlightResource>("Pages:DiffHighlight:Title"),
                    RequiredPermissions = [DiffHighlightPermissions.View],
                    Navigation = [new(category, MoIcons.Columns, 60)]
                });
            }));
    }
}

/// <summary>
/// Configures the text comparison workbench.
/// </summary>
public class ModuleDiffHighlightUIOption : ModuleOptions<ModuleDiffHighlightUI>;
