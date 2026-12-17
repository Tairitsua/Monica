using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.DevOps.UI.Git.Pages;
using Monica.DevOps.UI.Git.State;
using Monica.DevOps.UI.Localization;
using Monica.UI.Shell.Models;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the Git dashboard UI module.
/// </summary>
public static class ModuleGitUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the Git dashboard UI module.
        /// </summary>
        public ModuleRegistration<ModuleGitUI, ModuleGitUIOption> AddGitUI(Action<ModuleGitUIOption>? action = null)
        {
            return builder.AddModule<ModuleGitUI, ModuleGitUIOption>(action);
        }
    }
}

/// <summary>
/// Git dashboard UI module.
/// </summary>
public class ModuleGitUI : MonicaModule<ModuleGitUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleGit>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<GitResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<GitResource>(
                    "Monica.DevOps.Git", "Navigation:Category", 40,
                    parentId: BuiltInNavigationCategoryIds.Infrastructure,
                    icon: MoIcons.FileCode);

                registry.AddPage<UIGitRepositoriesPage>(new()
                {
                    Title = UIRegistryText.Localized<GitResource>("Pages:GitRepositories:Title"),
                    RequiredPermissions = [GitPermissions.View],
                    Navigation = [new(category, MoIcons.FileCode, 55)]
                });
                registry.AddPage<UIGitSyncHistoryPage>(new()
                {
                    Title = UIRegistryText.Localized<GitResource>("Pages:GitSyncHistory:Title"),
                    RequiredPermissions = [GitPermissions.View],
                    Navigation = [new(category, MoIcons.History, 56)]
                });
                registry.AddPage<UIGitCredentialsPage>(new()
                {
                    Title = UIRegistryText.Localized<GitResource>("Pages:GitCredentials:Title"),
                    RequiredPermissions = [GitPermissions.ManageCredentials],
                    Navigation = [new(category, MoIcons.Key, 57)]
                });
            }));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleGitUIOption> context)
    {
        context.Services.TryAddScoped<GitWorkspaceController>();
    }
}

/// <summary>
/// Options for the Git dashboard UI module.
/// </summary>
public class ModuleGitUIOption : ModuleOptions<ModuleGitUI>;
