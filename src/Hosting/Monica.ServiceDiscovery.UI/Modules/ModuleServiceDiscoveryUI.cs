using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ServiceDiscovery.UI.Localization;
using Monica.ServiceDiscovery.UI.Pages;
using Monica.ServiceDiscovery.UI.State;
using Monica.UI.Icons;
using Monica.UI.Routing;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleServiceDiscoveryUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the Service Discovery workspaces and their circuit-scoped UI state.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscoveryUI, ModuleServiceDiscoveryUIOption> AddServiceDiscoveryUI(
            Action<ModuleServiceDiscoveryUIOption>? configure = null)
        {
            return builder.AddModule<ModuleServiceDiscoveryUI, ModuleServiceDiscoveryUIOption>(configure);
        }
    }
}

public class ModuleServiceDiscoveryUI : MonicaModule<ModuleServiceDiscoveryUIOption>, IUIModule
{
    private sealed record ReplicaView(string AppId, string? Role = null, Guid? RunId = null, string? Tab = null);

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleServiceDiscovery>();
        module.Require<ModuleUIHost, ModuleUIHostOption>(static options => options.AddDestination(
            UIDestination.Create<ServiceDiscoveryPage, ReplicaView>("discovery.replicas", "Service replicas",
                view => UIDestination.Query(WorkbenchRoutes.Discovery, ("view", "replicas"), ("app", view.AppId),
                    ("role", view.Role), ("lens", view.Role is null ? null : "role"),
                    ("run", view.RunId?.ToString("N")), ("tab", view.Tab)),
                view => view.RunId is { } run ? $"{view.AppId}/{run:N}" : null, "Compare replicas of an application or inspect one exact run. Tabs: resources, evidence.")));
        module.Require<ModuleServiceEndpointDiscoveryUI>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<ServiceDiscoveryUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static navigation =>
            {
                var category = ModuleServiceEndpointDiscoveryUI.NavigationCategory;
                navigation.AddPage<ServiceDiscoveryPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Discovery:Registry:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Registry:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Cloud, 40)]
                });
                navigation.AddPage<ServiceDiscoveryDependenciesPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Dependencies:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Dependencies:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Workflow, 42)]
                });
                navigation.AddPage<ServiceDiscoveryDomainsPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Domains:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Domains:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Building, 43)]
                });
                navigation.AddPage<ServiceDiscoveryHostPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Host:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Host:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Monitor, 44)]
                });
            }, focusScope: ModuleServiceEndpointDiscoveryUI.NavigationCategory.Value));
    }

    public override void ConfigureServices(ModuleContext<ModuleServiceDiscoveryUIOption> context)
    {
        context.Services.AddScoped<ServiceDiscoveryPageState>();
    }
}

/// <summary>
/// Configures Service Discovery monitoring presentation.
/// </summary>
public class ModuleServiceDiscoveryUIOption : ModuleOptions<ModuleServiceDiscoveryUI>
{
    /// <summary>
    /// Gets metadata keys displayed directly in the service list.
    /// </summary>
    public List<string> DisplayMetadataKeys { get; set; } = [];

    /// <summary>
    /// Hides registered listening addresses in the roster, atlas, inspectors and current host, including copy controls.
    /// Defaults to <see langword="false"/>. This affects presentation only. Authorized readers still receive full metadata.
    /// </summary>
    public bool DisableListeningAddressDisplay { get; set; }

    /// <summary>
    /// Gets or sets the number of disappearances retained per service in this circuit. Defaults to 10. Zero disables history.
    /// </summary>
    public int MaxEvictedServiceRetentionCount { get; set; } = 10;
}
