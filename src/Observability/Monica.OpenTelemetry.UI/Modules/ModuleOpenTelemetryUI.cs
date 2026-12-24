using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.OpenTelemetry.UI.Localization;
using Monica.OpenTelemetry.UI.Pages;
using Monica.OpenTelemetry.UI.State;
using Monica.UI.Routing;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions used to register the Monica OpenTelemetry dashboard UI module.
/// </summary>
public static class ModuleOpenTelemetryUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the metrics dashboard. Select UseInProcessCollector separately to supply data.
        /// </summary>
        /// <param name="action">Optional module option configuration delegate.</param>
        /// <returns>The host-bound OpenTelemetry UI registration.</returns>
        public ModuleRegistration<ModuleOpenTelemetryUI, ModuleOpenTelemetryUIOption> AddOpenTelemetryUI(
            Action<ModuleOpenTelemetryUIOption>? action = null)
        {
            return builder.AddModule<ModuleOpenTelemetryUI, ModuleOpenTelemetryUIOption>(action);
        }
    }
}

/// <summary>
/// Contributes the metrics dashboard independently of telemetry collection.
/// </summary>
public class ModuleOpenTelemetryUI : MonicaModule<ModuleOpenTelemetryUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.AfterIfPresent<ModuleOpenTelemetry>();
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(OpenTelemetryPermissions.Declare);
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<OpenTelemetryUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<OpenTelemetryUIResource>(
                    "Monica.OpenTelemetry", "Navigation:Category", 40,
                    parentId: BuiltInNavigationCategoryIds.Monitor,
                    icon: MoIcons.ChartLine);

                registry.AddPage<OpenTelemetryDashboardPage>(new()
                {
                    Title = UIRegistryText.Localized<OpenTelemetryUIResource>("Pages:OpenTelemetryMetrics:Title"),
                    Description = UIRegistryText.Localized<OpenTelemetryUIResource>("Pages:OpenTelemetryMetrics:Description"),
                    PrimaryRoute = OpenTelemetryDashboardPage.PAGE_URL,
                    RequiredPermissions = [OpenTelemetryPermissions.View],
                    Navigation =
                    [
                        new(category, MoIcons.Radio, 12),
                        new(category, MoIcons.ChartLine, 13)
                        {
                            Route = OpenTelemetryDashboardPage.SERIES_URL,
                            Title = UIRegistryText.Localized<OpenTelemetryUIResource>("Pages:SeriesWorkbench:Title"),
                            Description = UIRegistryText.Localized<OpenTelemetryUIResource>("Pages:SeriesWorkbench:Description")
                        }
                    ]
                });
            }));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleOpenTelemetryUIOption> context)
    {
        if (context.Modules.TryGet<ModuleOpenTelemetry, ModuleOpenTelemetryOption>(out var options)
            && options is { EnableInProcessCollector: true })
            context.Services.AddScoped<OpenTelemetryDashboardPageStateFactory>();
    }
}

/// <summary>
/// Configuration options for the Monica OpenTelemetry dashboard UI module.
/// </summary>
public class ModuleOpenTelemetryUIOption : ModuleOptions<ModuleOpenTelemetryUI>
{
}
