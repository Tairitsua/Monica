using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Pages;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Monica.UI.Icons;
using MudBlazor;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the Monica.Configuration.UI module.
/// </summary>
public static class ModuleConfigurationUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the configuration operator console UI module.
        /// </summary>
        /// <param name="action">Optional module option configuration.</param>
        /// <returns>The host-bound module registration.</returns>
        public ModuleRegistration<ModuleConfigurationUI, ModuleConfigurationUIOption> AddConfigurationUI(
            Action<ModuleConfigurationUIOption>? action = null)
        {
            return builder.AddModule<ModuleConfigurationUI, ModuleConfigurationUIOption>(action);
        }
    }

}

/// <summary>
/// Operator console UI for Monica.Configuration.
/// </summary>
public sealed class ModuleConfigurationUI : MonicaModule<ModuleConfigurationUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleConfiguration>();
        module.Require<ModuleDiffHighlight>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<ConfigurationUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(
            static option => option.ConfigureNavigation(RegisterNavigation));
    }

    private static void RegisterNavigation(INavigationRegistryBuilder registry)
    {
        registry.RegisterLocalizedPage<ConfigurationStatePage, ConfigurationUIResource>(
            ConfigurationUiRoutes.STATE_ROUTE,
            "Pages:ConfigurationState:Title",
            MoIcons.Sliders,
            BuiltInNavigationCategoryIds.Configuration,
            addToNav: true,
            navOrder: 10,
            requiredPermission: ConfigurationPermissions.View);
        registry.RegisterLocalizedPage<ConfigurationHistoryPage, ConfigurationUIResource>(
            ConfigurationUiRoutes.HISTORY_ROUTE,
            "Pages:ConfigurationHistory:Title",
            MoIcons.History,
            BuiltInNavigationCategoryIds.Configuration,
            addToNav: true,
            navOrder: 20,
            requiredPermission: ConfigurationPermissions.View);
        registry.RegisterLocalizedPage<ConfigurationVersionsPage, ConfigurationUIResource>(
            ConfigurationUiRoutes.VERSIONS_ROUTE,
            "Pages:ConfigurationVersions:Title",
            MoIcons.Restore,
            BuiltInNavigationCategoryIds.Configuration,
            addToNav: true,
            navOrder: 25,
            requiredPermission: ConfigurationPermissions.View);
        registry.RegisterLocalizedPage<ConfigurationDebugPage, ConfigurationUIResource>(
            ConfigurationUiRoutes.DEBUG_ROUTE,
            "Pages:ConfigurationDebug:Title",
            MoIcons.Bug,
            BuiltInNavigationCategoryIds.Configuration,
            addToNav: true,
            navOrder: 30,
            requiredPermission: ConfigurationPermissions.ViewSensitive);
        registry.RegisterLocalizedPage<ConfigurationSourcesPage, ConfigurationUIResource>(
            ConfigurationUiRoutes.SOURCES_ROUTE,
            "Pages:ConfigurationSources:Title",
            MoIcons.Workflow,
            BuiltInNavigationCategoryIds.Configuration,
            addToNav: true,
            navOrder: 35,
            requiredPermission: ConfigurationPermissions.View);
        registry.RegisterLocalizedPage<ConfigurationStoragePage, ConfigurationUIResource>(
            ConfigurationUiRoutes.STORAGE_ROUTE,
            "Pages:ConfigurationStorage:Title",
            MoIcons.Database,
            BuiltInNavigationCategoryIds.Configuration,
            addToNav: true,
            navOrder: 40,
            requiredPermission: ConfigurationPermissions.View);
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleConfigurationUIOption> context)
    {
        var services = context.Services;
        services.AddScoped<ConfigurationStateStore>();

        services.AddScoped<ConfigurationJsonDraftService>();
        services.AddScoped<ConfigurationParameterPackageService>();

    }
}

/// <summary>
/// Configuration options for Monica.Configuration.UI.
/// </summary>
public class ModuleConfigurationUIOption : ModuleOptions<ModuleConfigurationUI>
{
    /// <summary>
    /// Gets or sets whether the save review includes a summary of logical services affected by the changed definitions.
    /// </summary>
    /// <remarks>
    /// This option is intended for microservice architectures in which multiple logical services share a Monica
    /// configuration store. It is enabled by default. The summary reflects current publisher metadata.
    /// Saving confirms the displayed review, and the mutation pipeline checks validation and concurrency.
    /// </remarks>
    public bool EnableAffectedServiceConfirmation { get; set; } = true;
}
