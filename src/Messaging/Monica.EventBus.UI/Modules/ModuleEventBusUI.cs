using Monica.EventBus.UI.Facades;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.EventBus.UI.Localization;
using Monica.EventBus.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.EventBus.UI.UIEventBus.State;
using Monica.EventBus.UI.UIEventBus.Support;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleEventBusUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configure the EventBusUI module
        /// </summary>
        public ModuleRegistration<ModuleEventBusUI, ModuleEventBusUIOption> AddEventBusUI(
            Action<ModuleEventBusUIOption>? action = null)
        {
            return builder.AddModule<ModuleEventBusUI, ModuleEventBusUIOption>(action);
        }
    }
}

/// <summary>
/// Event bus UI module
/// </summary>
public class ModuleEventBusUI : MonicaModule<ModuleEventBusUIOption>, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(EventBusPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(EventBusPermissions.View);
                permissions.Write(EventBusPermissions.Manage, PermissionTraits.Destructive);
            }, typeof(ModuleEventBusUI)));
        module.Require<ModuleEventBus>();
        module.Require<ModuleSystem>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(static option => option.AddResource<EventBusResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<EventBusResource>(
                    "Monica.EventBus.UI.EventBus", "Navigation:Category", 90,
                    parentId: BuiltInNavigationCategoryIds.Monitor,
                    icon: MoIcons.Network);

                registry.AddPage<UIEventBusMonitorPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusResource>("Pages:EventBusMonitor:Title"),
                    Description = UIRegistryText.Localized<EventBusResource>("Workbench:OverviewDescription"),
                    RequiredPermissions = [EventBusPermissions.View],
                    Navigation = [new(category, MoIcons.Network, 40)]
                });
                registry.AddPage<UIEventBusProvidersPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusResource>("Pages:EventBusProviders:Title"),
                    Description = UIRegistryText.Localized<EventBusResource>("Workbench:ProvidersDescription"),
                    RequiredPermissions = [EventBusPermissions.View],
                    Navigation = [new(category, MoIcons.Cloud, 41)]
                });
                registry.AddPage<UIEventBusSubscriptionsPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusResource>("Pages:EventBusSubscriptions:Title"),
                    Description = UIRegistryText.Localized<EventBusResource>("Workbench:SubscriptionsDescription"),
                    RequiredPermissions = [EventBusPermissions.View],
                    Navigation = [new(category, MoIcons.Route, 42)]
                });
                registry.AddPage<UIEventBusChangesPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusResource>("Pages:EventBusChanges:Title"),
                    Description = UIRegistryText.Localized<EventBusResource>("Workbench:ChangesDescription"),
                    RequiredPermissions = [EventBusPermissions.View],
                    Navigation = [new(category, MoIcons.History, 43)]
                });
                registry.AddPage<UIEventBusTestToolsPage>(new()
                {
                    Title = UIRegistryText.Localized<EventBusResource>("Pages:EventBusTestTools:Title"),
                    Description = UIRegistryText.Localized<EventBusResource>("Workbench:TestToolsDescription"),
                    RequiredPermissions = [EventBusPermissions.Manage],
                    Navigation = [new(category, MoIcons.Flask, 44)]
                });
            }));
    }

    public override void ConfigureServices(ModuleContext<ModuleEventBusUIOption> context)
    {
        var services = context.Services;
        // Register as Singleton to maintain real-time subscription status
        services.AddSingleton<EventBusMonitorService>();
        services.AddScoped<EventBusFacade>();

        // Register a test service for distributed event bus testing
        services.AddScoped<EventBusTestService>();

        // Register the Provider Discovery Service
        services.AddScoped<EventBusProviderDiscoveryService>();
        services.AddScoped<EventBusWorkbenchState>();
    }
}

/// <summary>
/// EventBusUI module options
/// </summary>
public class ModuleEventBusUIOption : ModuleOptions<ModuleEventBusUI>
{
    /// <summary>
    /// Maximum number of recent messages retained by each active row-level test listener.
    /// The default is 20. Increase this when developers need a longer listener history during
    /// manual diagnostics; the limit is applied per active listener and older messages are
    /// discarded as new messages arrive.
    /// </summary>
    public int TestListenerMessageLimit { get; set; } = 20;
}
