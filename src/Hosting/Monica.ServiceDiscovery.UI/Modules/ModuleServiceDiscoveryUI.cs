using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ServiceDiscovery.UI.Localization;
using Monica.ServiceDiscovery.UI.Pages;
using Monica.ServiceDiscovery.UI.UIServiceDiscovery.State;
using Monica.ServiceDiscovery.UI.UIServiceDiscovery.Support;
using Monica.UI.Icons;
using Monica.UI.Shell.Models;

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
                navigation.AddPage<UIServiceDiscoveryPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Pages:ServiceDiscovery:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Registry:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Cloud, 40)]
                });
                navigation.AddPage<UIServiceDiscoveryAtlasPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Atlas:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Atlas:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View]
                });
                navigation.AddPage<UIServiceDiscoveryDependenciesPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Dependencies:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Dependencies:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Workflow, 42)]
                });
                navigation.AddPage<UIServiceDiscoveryDomainsPage>(new()
                {
                    Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Domains:Title"),
                    Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Domains:Description"),
                    RequiredPermissions = [ServiceDiscoveryPermissions.View],
                    Navigation = [new(category, MoIcons.Building, 43)]
                });
                navigation.AddPage<UIServiceDiscoveryHostPage>(new()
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
