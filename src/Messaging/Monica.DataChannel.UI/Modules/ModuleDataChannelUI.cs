using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.DataChannel.UI.Localization;
using Monica.DataChannel.UI.Pages;
using Monica.DataChannel.UI.UIDataChannel.State;
using Monica.UI.Shell.Models;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// UI module for DataChannel.
/// Provides the management interface for DataChannel.
/// </summary>
public class ModuleDataChannelUI : MonicaModule<ModuleDataChannelUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleDataChannel>();
        module.Require<ModuleStackTraceUI>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<DataChannelResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<DataChannelResource>(
                    "Monica.DataChannel", "Navigation:Category", 80,
                    parentId: BuiltInNavigationCategoryIds.Monitor,
                    icon: MoIcons.Route);

                registry.AddPage<UIDataChannelPage>(new()
                {
                    Title = UIRegistryText.Localized<DataChannelResource>("Pages:DataChannelManage:Title"),
                    Description = UIRegistryText.Localized<DataChannelResource>("Workbench:DirectoryDescription"),
                    RequiredPermissions = [DataChannelPermissions.View],
                    Navigation = [new(category, MoIcons.Route, 30)]
                });
                registry.AddPage<UIDataChannelExceptionsPage>(new()
                {
                    Title = UIRegistryText.Localized<DataChannelResource>("Pages:DataChannelExceptions:Title"),
                    Description = UIRegistryText.Localized<DataChannelResource>("Workbench:ExceptionsDescription"),
                    RequiredPermissions = [DataChannelPermissions.View],
                    Navigation = [new(category, MoIcons.Warning, 31)]
                });
            }));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleDataChannelUIOption> context)
    {
        context.Services.AddScoped<DataChannelWorkbenchState>();
    }
}

public static class ModuleDataChannelUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the DataChannelUI module.
        /// </summary>
        public ModuleRegistration<ModuleDataChannelUI, ModuleDataChannelUIOption> AddDataChannelUI(
            Action<ModuleDataChannelUIOption>? action = null)
        {
            return builder.AddModule<ModuleDataChannelUI, ModuleDataChannelUIOption>(action);
        }
    }
}

/// <summary>
/// Options for the DataChannel UI module.
/// </summary>
public class ModuleDataChannelUIOption : ModuleOptions<ModuleDataChannelUI>
{
}
