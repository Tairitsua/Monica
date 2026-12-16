using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.StateStore.UI.Pages;
using Monica.StateStore.UI.Localization;
using Monica.StateStore.UI.Facades;
using Monica.StateStore.UI.Services.Browser;
using Monica.UI.Shell.Models;
using Monica.UI.Localization;
using Monica.UI.Icons;
using MudBlazor;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleStateStoreUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configure the StateStoreUI module
        /// </summary>
        public ModuleRegistration<ModuleStateStoreUI, ModuleStateStoreUIOption> AddStateStoreUI(
            Action<ModuleStateStoreUIOption>? action = null)
        {
            return builder.AddModule<ModuleStateStoreUI, ModuleStateStoreUIOption>(action);
        }
    }
}

/// <summary>
/// StateStore UI module - provides state storage management interface
/// </summary>
public class ModuleStateStoreUI : MonicaModule<ModuleStateStoreUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(StateStorePermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(StateStorePermissions.View, PermissionTraits.Sensitive);
                permissions.Write(StateStorePermissions.Write);
                permissions.Write(StateStorePermissions.Delete, PermissionTraits.Destructive);
            }, typeof(ModuleStateStoreUI)));
        module.Require<ModuleStateStore>();
        module.Require<ModuleSystem>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(static option =>
        {
            option.AddResource<StateStoreResource>();
        });
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<StateStoreResource>(
                    "Monica.StateStore", "Navigation:Category", 20,
                    parentId: BuiltInNavigationCategoryIds.Debug,
                    icon: MoIcons.Database);

                registry.RegisterLocalizedPage<UIStateStoreDashboardPage, StateStoreResource>(
                    UIStateStoreDashboardPage.PAGE_URL,
                    "Pages:StateStoreManage:Title",
                    MoIcons.Database,
                    category,
                    addToNav: true,
                    navOrder: 20,
                    requiredPermission: StateStorePermissions.View);
                registry.RegisterLocalizedPage<UIStateStoreProvidersPage, StateStoreResource>(
                    UIStateStoreProvidersPage.PAGE_URL,
                    "Workbench:Providers",
                    MoIcons.Database,
                    category,
                    addToNav: true,
                    navOrder: 10,
                    requiredPermission: StateStorePermissions.View);
            }));
    }

    public override void ConfigureServices(ModuleContext<ModuleStateStoreUIOption> context)
    {
        var services = context.Services;
        services.AddScoped<StateStoreFacade>();
        services.AddSingleton<IStateStoreBrowserApi, RedisStateStoreBrowserApi>();
        services.AddSingleton<IStateStoreBrowserApi, MemoryStateStoreBrowserApi>();
        services.AddSingleton<IStateStoreBrowserApi, FallbackStateStoreBrowserApi>();
    }
}

/// <summary>
/// StateStore UI module options
/// </summary>
public class ModuleStateStoreUIOption : ModuleOptions<ModuleStateStoreUI>
{
    /// <summary>
    /// Default glob submitted when the Data browser opens a scan-capable provider. Defaults to <c>*</c>.
    /// </summary>
    public string DefaultScanPattern { get; set; } = "*";

    /// <summary>
    /// Maximum number of matches displayed from one completed scan. Defaults to 50. The scan counts all matches.
    /// </summary>
    public int MaxKeysPerPage { get; set; } = 50;

    /// <summary>
    /// Runs the initial scan when opening a scan-capable provider without a committed URL query. Defaults to true.
    /// Turn it off when operators should explicitly submit a pattern before the provider enumerates keys.
    /// </summary>
    public bool AutoScanOnOpen { get; set; } = true;
}
