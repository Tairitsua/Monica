using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Pages;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.UI.Routing;
using Monica.UI.Icons;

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
        module.Require<ModuleUIHost, ModuleUIHostOption>(static options =>
        {
            options.AddDestination(UIDestination.Create<ConfigurationHistoryPage, HistoryView>("configuration.history",
                "Configuration history", view => UIDestination.Query(WorkbenchRoutes.ConfigurationHistory,
                    ("groupId", view.GroupId), ("from", view.From?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
                    ("to", view.To?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))),
                description: "Change history by group and inclusive calendar dates."));
            options.AddDestination(UIDestination.Create<ConfigurationStatePage, FieldView>("configuration.state",
                "Configuration state", view => UIDestination.Query(WorkbenchRoutes.ConfigurationState,
                    ("definitionKey", view.DefinitionKey), ("path", view.Path), ("q", view.Search)),
                view => view.DefinitionKey is null ? null : $"{view.DefinitionKey}/{view.Path}"));
        });
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<ConfigurationUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(
            static option => option.ConfigureNavigation(RegisterNavigation));
    }

    private sealed record HistoryView(string? GroupId = null, DateOnly? From = null, DateOnly? To = null);
    private sealed record FieldView(string? DefinitionKey = null, string? Path = null, string? Search = null);

    private static void RegisterNavigation(INavigationRegistryBuilder registry)
    {
        registry.AddPage<ConfigurationStatePage>(new()
        {
            Title = UIRegistryText.Localized<ConfigurationUIResource>("Pages:ConfigurationState:Title"),
            RequiredPermissions = [ConfigurationPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.Configuration, MoIcons.Sliders, 10)]
        });
        registry.AddPage<ConfigurationHistoryPage>(new()
        {
            Title = UIRegistryText.Localized<ConfigurationUIResource>("Pages:ConfigurationHistory:Title"),
            RequiredPermissions = [ConfigurationPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.Configuration, MoIcons.History, 20)]
        });
        registry.AddPage<ConfigurationDebugPage>(new()
        {
            Title = UIRegistryText.Localized<ConfigurationUIResource>("Pages:ConfigurationDebug:Title"),
            RequiredPermissions = [ConfigurationPermissions.ViewSensitive],
        });
        registry.AddPage<ConfigurationSourcesPage>(new()
        {
            Title = UIRegistryText.Localized<ConfigurationUIResource>("Workbench:Diagnostics"),
            RequiredPermissions = [ConfigurationPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.Configuration, MoIcons.Workflow, 35)]
        });
        registry.AddPage<ConfigurationStoragePage>(new()
        {
            Title = UIRegistryText.Localized<ConfigurationUIResource>("Pages:ConfigurationStorage:Title"),
            RequiredPermissions = [ConfigurationPermissions.View],
        });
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
}
