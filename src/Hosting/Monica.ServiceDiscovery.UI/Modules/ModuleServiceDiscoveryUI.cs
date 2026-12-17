using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ServiceDiscovery.UI.Localization;
using Monica.ServiceDiscovery.UI.Pages;
using Monica.ServiceDiscovery.UI.UIServiceDiscovery.State;
using Monica.ServiceDiscovery.UI.UIServiceDiscovery.Support;
using Monica.UI.Icons;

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
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleServiceDiscovery>();
        module.Require<ModuleServiceEndpointDiscoveryUI>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<ServiceDiscoveryUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static navigation =>
            {
                var category = ModuleServiceEndpointDiscoveryUI.NavigationCategory;
                navigation.RegisterLocalizedPage<UIServiceDiscoveryPage, ServiceDiscoveryUIResource>(
                    UIServiceDiscoveryPage.SERVICE_DISCOVERY_DEBUG_URL,
                    "Pages:ServiceDiscovery:Title",
                    MoIcons.Cloud,
                    category,
                    addToNav: true,
                    navOrder: 40,
                    descriptionKey: "Workbench:Views:Registry:Description",
                    requiredPermission: ServiceDiscoveryPermissions.View);
                navigation.RegisterLocalizedPage<UIServiceDiscoveryAtlasPage, ServiceDiscoveryUIResource>(
                    UIServiceDiscoveryAtlasPage.PAGE_URL, "Workbench:Views:Atlas:Title", MoIcons.ChartScatter,
                    category, addToNav: false, navOrder: 41, descriptionKey: "Workbench:Views:Atlas:Description",
                    requiredPermission: ServiceDiscoveryPermissions.View);
                navigation.RegisterLocalizedPage<UIServiceDiscoveryDependenciesPage, ServiceDiscoveryUIResource>(
                    UIServiceDiscoveryDependenciesPage.PAGE_URL, "Workbench:Views:Dependencies:Title", MoIcons.Workflow,
                    category, addToNav: true, navOrder: 42, descriptionKey: "Workbench:Views:Dependencies:Description",
                    requiredPermission: ServiceDiscoveryPermissions.View);
                navigation.RegisterLocalizedPage<UIServiceDiscoveryDomainsPage, ServiceDiscoveryUIResource>(
                    UIServiceDiscoveryDomainsPage.PAGE_URL, "Workbench:Views:Domains:Title", MoIcons.Building,
                    category, addToNav: true, navOrder: 43, descriptionKey: "Workbench:Views:Domains:Description",
                    requiredPermission: ServiceDiscoveryPermissions.View);
                navigation.RegisterLocalizedPage<UIServiceDiscoveryHostPage, ServiceDiscoveryUIResource>(
                    UIServiceDiscoveryHostPage.PAGE_URL, "Workbench:Views:Host:Title", MoIcons.Monitor,
                    category, addToNav: true, navOrder: 44, descriptionKey: "Workbench:Views:Host:Description",
                    requiredPermission: ServiceDiscoveryPermissions.View);
            }, focusScope: ModuleServiceEndpointDiscoveryUI.NavigationCategory.Value));
    }

    public override void ConfigureServices(ModuleContext<ModuleServiceDiscoveryUIOption> context)
    {
        context.Services.AddScoped<ServiceInstanceEvictionTracker>();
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
    /// Gets or sets the maximum evicted instances retained per service.
    /// </summary>
    public int MaxEvictedServiceRetentionCount { get; set; } = 10;
}
