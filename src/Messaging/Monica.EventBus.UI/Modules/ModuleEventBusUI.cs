using Monica.EventBus.UI.Facades;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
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
public class ModuleEventBusUI : MonicaModule<ModuleEventBusUIOption>, IWebHostRequiredModule, IUIModule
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
        module.Require<ModuleResultEnvelope>();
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

    public override void ConfigureEndpoints(WebModuleContext<ModuleEventBusUIOption> context)
    {
        var app = context.ApplicationBuilder;
        var localizer = app.ApplicationServices.GetRequiredService<IStringLocalizer<EventBusResource>>();

        UseEndpoints(context, endpoints =>
        {
            var tagName = Option.GetApiGroupName();

            // Get all subscriptions
            endpoints.MapGet("/eventbus-ui/subscriptions",
                async ([FromServices] EventBusFacade service) =>
                {
                    var result = await service.GetAllSubscriptionsAsync();
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.View)
                .WithName(localizer["Api:Subscriptions:List:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:Subscriptions:List:Summary"].Value)
                .WithDescription(localizer["Api:Subscriptions:List:Description"].Value);

            // Get subscription details
            endpoints.MapGet("/eventbus-ui/subscriptions/{id:guid}",
                async ([FromRoute] Guid id,
                       [FromServices] EventBusFacade service) =>
                {
                    var subscriptionId = new EventBus.Models.EventSubscriptionId(id);
                    var result = await service.GetSubscriptionByIdAsync(subscriptionId);
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.View)
                .WithName(localizer["Api:Subscriptions:Detail:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:Subscriptions:Detail:Summary"].Value)
                .WithDescription(localizer["Api:Subscriptions:Detail:Description"].Value);

            // Get statistics
            endpoints.MapGet("/eventbus-ui/statistics",
                async ([FromServices] EventBusFacade service) =>
                {
                    var result = await service.GetStatisticsAsync();
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.View)
                .WithName(localizer["Api:Subscriptions:Statistics:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:Subscriptions:Statistics:Summary"].Value)
                .WithDescription(localizer["Api:Subscriptions:Statistics:Description"].Value);

            // Get runtime status of all topic subscriptions
            endpoints.MapGet("/eventbus-ui/topic-status",
                async ([FromServices] EventBusFacade service) =>
                {
                    var result = await service.GetAllTopicStatusesAsync();
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.View)
                .WithName(localizer["Api:TopicStatus:List:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:TopicStatus:List:Summary"].Value)
                .WithDescription(localizer["Api:TopicStatus:List:Description"].Value);

            // Activate subscription
            endpoints.MapPost("/eventbus-ui/subscriptions/{id:guid}/activate",
                async ([FromRoute] Guid id,
                       [FromServices] EventBusFacade service) =>
                {
                    var subscriptionId = new EventBus.Models.EventSubscriptionId(id);
                    var result = await service.ActivateSubscriptionAsync(subscriptionId);
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.Manage)
                .WithName(localizer["Api:Subscriptions:Activate:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:Subscriptions:Activate:Summary"].Value)
                .WithDescription(localizer["Api:Subscriptions:Activate:Description"].Value);

            // Deactivate subscription
            endpoints.MapPost("/eventbus-ui/subscriptions/{id:guid}/deactivate",
                async ([FromRoute] Guid id,
                       [FromServices] EventBusFacade service) =>
                {
                    var subscriptionId = new EventBus.Models.EventSubscriptionId(id);
                    var result = await service.DeactivateSubscriptionAsync(subscriptionId);
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.Manage)
                .WithName(localizer["Api:Subscriptions:Deactivate:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:Subscriptions:Deactivate:Summary"].Value)
                .WithDescription(localizer["Api:Subscriptions:Deactivate:Description"].Value);

            // Remove subscription
            endpoints.MapDelete("/eventbus-ui/subscriptions/{id:guid}",
                async ([FromRoute] Guid id,
                       [FromServices] EventBusFacade service) =>
                {
                    var subscriptionId = new EventBus.Models.EventSubscriptionId(id);
                    var result = await service.UnsubscribeAsync(subscriptionId);
                    return result.GetResponse();
                })
                .RequirePermission(EventBusPermissions.Manage)
                .WithName(localizer["Api:Subscriptions:Remove:Name"].Value)
                .WithTags(tagName)
                .WithSummary(localizer["Api:Subscriptions:Remove:Summary"].Value)
                .WithDescription(localizer["Api:Subscriptions:Remove:Description"].Value);
        });
    }
}

/// <summary>
/// EventBusUI module options
/// </summary>
public class ModuleEventBusUIOption : MinimalApiModuleOptions<ModuleEventBusUI>
{
    /// <summary>
    /// Maximum number of recent messages retained by each active row-level test listener.
    /// The default is 20. Increase this when developers need a longer listener history during
    /// manual diagnostics; the limit is applied per active listener and older messages are
    /// discarded as new messages arrive.
    /// </summary>
    public int TestListenerMessageLimit { get; set; } = 20;
}
