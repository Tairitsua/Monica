using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.DataChannel.UI.Localization;
using Monica.DataChannel.UI.Pages;
using Monica.DataChannel.UI.State;
using Monica.UI.Routing;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Shows setup status and channel diagnostics. Authorized operators can inspect captures and clear history.
/// Setup lifecycle commands and channel reinitialization stay in host code.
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
                    "Monica.DataChannel", "Navigation:Category", 50,
                    parentId: BuiltInNavigationCategoryIds.Infrastructure,
                    icon: MoIcons.Route);

                registry.AddPage<DataChannelPage>(new()
                {
                    Title = UIRegistryText.Localized<DataChannelResource>("Pages:DataChannelManage:Title"),
                    Description = UIRegistryText.Localized<DataChannelResource>("Workbench:DirectoryDescription"),
                    RequiredPermissions = [DataChannelPermissions.View],
                    Navigation = [new(category, MoIcons.Route, 30)]
                });
                registry.AddPage<DataChannelExceptionsPage>(new()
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
        /// Adds the DataChannel workbench for diagnostics, history clearing and message capture.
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
