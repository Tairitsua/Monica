using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.StateStore.UI.Pages;
using Monica.StateStore.UI.Localization;
using Monica.StateStore.UI.Facades;
using Monica.StateStore.UI.Services.Browser;
using Monica.UI.Routing;
using Monica.UI.Localization;
using Monica.UI.Icons;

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
                    parentId: BuiltInNavigationCategoryIds.Infrastructure,
                    icon: MoIcons.Database);

                registry.AddPage<StateStoreDashboardPage>(new()
                {
                    Title = UIRegistryText.Localized<StateStoreResource>("Pages:StateStoreManage:Title"),
                    RequiredPermissions = [StateStorePermissions.View],
                    Navigation = [new(category, MoIcons.Database, 10)]
                });
                registry.AddPage<StateStoreProvidersPage>(new()
                {
                    Title = UIRegistryText.Localized<StateStoreResource>("Workbench:Providers"),
                    RequiredPermissions = [StateStorePermissions.View],
                    Navigation = [new(category, MoIcons.Database, 20)]
                });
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
    /// Initial pattern offered by the data browser. Defaults to <c>*</c>, which matches every key.
    /// </summary>
    public string DefaultScanPattern { get; set; } = "*";

    /// <summary>
    /// Maximum number of matches displayed from one completed scan. Defaults to 50. The scan counts all matches.
    /// </summary>
    public int MaxKeysPerPage { get; set; } = 50;

    /// <summary>
    /// Runs <see cref="DefaultScanPattern"/> when opening a scan-capable provider without a submitted query.
    /// Defaults to false. Enable only when counting every match on open is acceptable.
    /// </summary>
    public bool AutoScanOnOpen { get; set; }
}
