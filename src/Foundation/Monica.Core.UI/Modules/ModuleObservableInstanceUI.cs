using Monica.Core.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Shell.Models;
using Monica.Core.UI.UIObservableInstance.Support;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleObservableInstanceUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configure the ObservableInstanceUI module
        /// </summary>
        public ModuleRegistration<ModuleObservableInstanceUI, ModuleObservableInstanceUIOption> AddObservableInstanceUI(
            Action<ModuleObservableInstanceUIOption>? action = null)
        {
            return builder.AddModule<ModuleObservableInstanceUI, ModuleObservableInstanceUIOption>(action);
        }
    }
}

/// <summary>
/// ObservableInstance UI module
/// </summary>
public class ModuleObservableInstanceUI : MonicaModule<ModuleObservableInstanceUIOption>, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleObservableInstance>();
        // Exception panes render StackTraceViewer, which needs the parser registered by the stack trace UI module.
        module.Require<ModuleStackTraceUI>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<ObservableInstanceResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<ObservableInstanceResource>(
                    "Monica.UI.ObservableInstances", "Navigation:Category", 10,
                    parentId: BuiltInNavigationCategoryIds.Debug,
                    icon: MoIcons.Pulse);

                registry.AddPage<UIObservableInstanceMonitorPage>(new()
                {
                    Title = UIRegistryText.Localized<ObservableInstanceResource>("Design:MonitorTitle"),
                    RequiredPermissions = [ObservableInstancePermissions.View],
                    Navigation = [new(category, MoIcons.Package, 50)]
                });
                registry.AddPage<UIObservableInstanceRegistryPage>(new()
                {
                    Title = UIRegistryText.Localized<ObservableInstanceResource>("Workbench:InstancesTitle"),
                    RequiredPermissions = [ObservableInstancePermissions.View]
                });
                registry.AddPage<UIObservableInstanceGroupsPage>(new()
                {
                    Title = UIRegistryText.Localized<ObservableInstanceResource>("Workbench:GroupsTitle"),
                    RequiredPermissions = [ObservableInstancePermissions.View]
                });
                registry.AddPage<UIObservableInstanceExceptionsPage>(new()
                {
                    Title = UIRegistryText.Localized<ObservableInstanceResource>("Design:ExceptionsTitle"),
                    RequiredPermissions = [ObservableInstancePermissions.View],
                    Navigation = [new(category, MoIcons.Error, 53)]
                });
            }));
    }

    public override void ConfigureServices(ModuleContext<ModuleObservableInstanceUIOption> context)
    {
        // The query service is stateless; the Blazor circuit owns workspace evidence and filters.
        context.Services.AddScoped<ObservableInstanceMonitorService>();
        context.Services.AddScoped<ObservableWorkspaceState>();
    }
}

/// <summary>
/// ObservableInstanceUI module options
/// </summary>
public class ModuleObservableInstanceUIOption : ModuleOptions<ModuleObservableInstanceUI>
{
}
