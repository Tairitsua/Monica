using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Kafka.UI.Localization;
using Monica.Kafka.UI.Pages;
using Monica.Kafka.UI.State;
using Monica.UI.Routing;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the Kafka EventBus console UI module.
/// </summary>
public static class ModuleKafkaUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the Kafka EventBus console UI.
        /// </summary>
        /// <param name="action">Optional UI module option configuration.</param>
        /// <returns>The host-bound Kafka EventBus UI registration.</returns>
        public ModuleRegistration<ModuleKafkaUI, ModuleKafkaUIOption> AddKafkaUI(
            Action<ModuleKafkaUIOption>? action = null)
        {
            return builder.AddModule<ModuleKafkaUI, ModuleKafkaUIOption>(action);
        }
    }
}

/// <summary>
/// Kafka EventBus management console UI module.
/// </summary>
public sealed class ModuleKafkaUI : MonicaModule<ModuleKafkaUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleKafkaManagement>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<EventBusKafkaResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<EventBusKafkaResource>(
                    "monica.kafka", "Pages:EventBusKafka:Title", 38,
                    parentId: BuiltInNavigationCategoryIds.Infrastructure,
                    icon: MoIcons.Database,
                    descriptionKey: "Workbench:CategoryDescription");
                registry.AddPage<KafkaPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Titles:Overview"),
                    Description = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Descriptions:Overview"),
                    RequiredPermissions = [KafkaPermissions.View],
                    Navigation = [new(category, MoIcons.Dashboard, 0)]
                });
                registry.AddPage<KafkaClustersPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Titles:Clusters"),
                    Description = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Descriptions:Clusters"),
                    RequiredPermissions = [KafkaPermissions.View],
                    Navigation = [new(category, MoIcons.Server, 1)]
                });
                registry.AddPage<KafkaTopicsPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Titles:Topics"),
                    Description = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Descriptions:Topics"),
                    RequiredPermissions = [KafkaPermissions.View],
                    Navigation = [new(category, MoIcons.Folder, 2)]
                });
                registry.AddPage<KafkaConsumerGroupsPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Titles:ConsumerGroups"),
                    Description = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Descriptions:ConsumerGroups"),
                    RequiredPermissions = [KafkaPermissions.View],
                    Navigation = [new(category, MoIcons.Users, 3)]
                });
                registry.AddPage<KafkaPerformancePage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Titles:Performance"),
                    Description = UIRegistryText.Localized<EventBusKafkaResource>("Workbench:Descriptions:Performance"),
                    RequiredPermissions = [KafkaPermissions.View],
                    Navigation = [new(category, MoIcons.HeartPulse, 4)]
                });
            }));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleKafkaUIOption> context)
    {
        var services = context.Services;
        services.AddScoped<KafkaPageState>();
        services.AddScoped<KafkaPerformancePollingState>();
        services.AddScoped<KafkaConsumerMetricsPollingStateFactory>();
        services.AddScoped<KafkaWorkbenchSessionFactory>();
    }
}

/// <summary>
/// Configuration options for the Kafka EventBus console UI module.
/// </summary>
public sealed class ModuleKafkaUIOption : ModuleOptions<ModuleKafkaUI>
{
    /// <summary>
    /// Gets or sets whether to start periodic sampling on the performance page and refresh missing or stale overview and group metrics after rendering.
    /// </summary>
    /// <remarks>
    /// The page still provides a manual capture button when this is disabled. The default is
    /// enabled. Cluster configuration never starts a performance capture.
    /// Each composing workbench owns and retires its sampler; navigation does not borrow another route's loop.
    /// </remarks>
    public bool EnablePerformanceAutoRefresh { get; set; } = true;

    /// <summary>
    /// Gets or sets the default interval used by the live performance sampler.
    /// </summary>
    /// <remarks>
    /// The default is five seconds. Users can change the interval in the performance workspace for the
    /// current routed session; this option controls the initial value for new sessions.
    /// </remarks>
    public TimeSpan PerformanceRefreshInterval { get; set; } = TimeSpan.FromSeconds(5);
}
