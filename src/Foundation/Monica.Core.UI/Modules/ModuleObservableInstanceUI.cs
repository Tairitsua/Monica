using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Routing;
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
                registry.AddPage<ObservableInstanceMonitorPage>(new()
                {
                    Title = UIRegistryText.Localized<ObservableInstanceResource>("Design:MonitorTitle"),
                    RequiredPermissions = [ObservableInstancePermissions.View],
                    Navigation = [new(BuiltInNavigationCategoryIds.Runtime, MoIcons.Pulse, 40)]
                });
                registry.AddPage<ObservableInstanceExceptionsPage>(new()
                {
                    Title = UIRegistryText.Localized<ObservableInstanceResource>("Design:ExceptionsTitle"),
                    RequiredPermissions = [ObservableInstancePermissions.View],
                    Navigation = [new(BuiltInNavigationCategoryIds.Runtime, MoIcons.Bug, 50)]
                });
            }));
    }
}

/// <summary>
/// ObservableInstanceUI module options
/// </summary>
public class ModuleObservableInstanceUIOption : ModuleOptions<ModuleObservableInstanceUI>
{
}
