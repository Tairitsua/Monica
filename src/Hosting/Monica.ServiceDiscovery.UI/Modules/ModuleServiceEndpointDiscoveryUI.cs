using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ServiceDiscovery.UI.Localization;
using Monica.ServiceDiscovery.UI.Pages;
using Monica.UI.Icons;
using Monica.UI.Shell.Models;

namespace Monica.Modules;

/// <summary>Endpoint diagnostics page, usable without registry membership or a state store.</summary>
public sealed class ModuleServiceEndpointDiscoveryUI : MonicaModule<ModuleServiceEndpointDiscoveryUIOption>, IUIModule
{
    internal static NavigationCategoryId NavigationCategory { get; } = NavigationCategoryId.Create("Monica.ServiceDiscovery");

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleServiceEndpointDiscovery>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(o => o.AddResource<ServiceDiscoveryUIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(o => o.ConfigureNavigation(n =>
        {
            var category = n.RegisterLocalizedCategory<ServiceDiscoveryUIResource>(
                NavigationCategory.Value, "Navigation:Category", 100,
                parentId: BuiltInNavigationCategoryIds.Monitor, icon: MoIcons.Cloud);
            n.AddPage<UIServiceDiscoveryEndpointsPage>(new()
            {
                Title = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Endpoints:Title"),
                Description = UIRegistryText.Localized<ServiceDiscoveryUIResource>("Workbench:Views:Endpoints:Description"),
                RequiredPermissions = [ServiceDiscoveryPermissions.View],
                Navigation = [new(category, MoIcons.Network, 45)]
            });
        }, focusScope: NavigationCategory.Value));
    }
}

/// <summary>Endpoint page registration; runtime limits belong to ModuleServiceEndpointDiscoveryOption.</summary>
public sealed class ModuleServiceEndpointDiscoveryUIOption : ModuleOptions<ModuleServiceEndpointDiscoveryUI>;

/// <summary>Registration of the optional endpoint diagnostics page.</summary>
public static class ModuleServiceEndpointDiscoveryUIBuilderExtensions
{
    /// <summary>Adds the endpoint diagnostics page without enabling instance registration.</summary>
    public static ModuleRegistration<ModuleServiceEndpointDiscoveryUI, ModuleServiceEndpointDiscoveryUIOption>
        AddServiceEndpointDiscoveryUI(this IMonicaBuilder builder) =>
        builder.AddModule<ModuleServiceEndpointDiscoveryUI, ModuleServiceEndpointDiscoveryUIOption>();
}
