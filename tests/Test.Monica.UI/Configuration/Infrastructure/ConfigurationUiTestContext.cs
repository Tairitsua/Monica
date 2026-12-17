using Test.Monica.UI.Shell.Support;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Monica.Configuration.Facades;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Support;
using Monica.Testing.Localization;
using Monica.Modules;
using Monica.UI.Shared.Components.Dialogs;

namespace Test.Monica.Configuration.UI.Infrastructure;

internal sealed class ConfigurationUiTestContext : BunitContext
{
    internal IRenderedComponent<MoDialogOutlet> DialogOutlet { get; }

    internal ConfigurationUiTestContext(
        ConfigurationFacade? facade = null,
        ModuleConfigurationUIOption? option = null,
        Action<IServiceCollection>? configureServices = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Monica.UI.Primitives/modal.js").Mode = JSRuntimeMode.Loose;
        Services.AddScoped<MoDialogs>();
        Services.AddScoped<MoNotifications>();
        Services.AddPagePermissions();
        Services.AddOptions<ModuleUIConsoleOption>();
        Services.AddOptions<ModuleClockOption>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<global::Monica.UI.Localization.SharedResource>, EchoStringLocalizer<global::Monica.UI.Localization.SharedResource>>();
        Services.AddSingleton<IStringLocalizer<ConfigurationUIResource>, EchoStringLocalizer<ConfigurationUIResource>>();
        Services.AddSingleton<IOptions<ModuleConfigurationUIOption>>(Options.Create(option ?? new ModuleConfigurationUIOption()));
        if (facade is not null)
        {
            Services.AddSingleton(facade);
        }

        configureServices?.Invoke(Services);
        DialogOutlet = Render<MoDialogOutlet>();
    }
}
