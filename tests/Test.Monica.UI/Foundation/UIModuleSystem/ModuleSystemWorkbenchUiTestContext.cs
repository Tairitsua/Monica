using Monica.Core.Identity;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Authorization;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.Modules;
using Monica.Testing.Localization;
using Monica.UI.Hosting;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Shell.Support;

namespace Test.Monica.UI.UIModuleSystem;

internal sealed class ModuleSystemWorkbenchUiTestContext : BunitContext
{
    internal ModuleSystemWorkbenchUiTestContext(
        IStringLocalizer<ModuleSystemResource>? moduleSystemLocalizer = null,
        Action<IServiceCollection>? configureServices = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<MoDialogs>();
        Services.AddScoped<MoNotifications>();
        Services.AddOptions();
        Services.AddScoped<UIBrowserLifetime>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<ModuleSystemResource>>(
            moduleSystemLocalizer ?? new EchoStringLocalizer<ModuleSystemResource>());
        Services.AddSingleton<IStringLocalizer<SharedResource>>(new EchoStringLocalizer<SharedResource>());
        configureServices?.Invoke(Services);

        var pages = new PageRegistry();
        ConsoleCategories.Register(pages);
        pages.RegisterPage<ModuleSystemPage>(
            ModuleSystemPage.MODULE_SYSTEM_DASHBOARD_URL,
            "Module system",
            requiredPermission: ModuleSystemPermissions.View);
        pages.Seal();
        Services.AddSingleton<IPageCatalog>(pages);
        Services.AddCallerIdentity();
        Services.AddAuthorizationCore();
        Services.AddScoped<PageAccessEvaluator>();
        SetRendererInfo(new RendererInfo("Server", true));
    }
}
