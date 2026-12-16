using Monica.Core.Authorization;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Modules;
using Monica.Testing.Localization;
using Monica.Core.UI.Localization;
using Monica.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Shell.Support;
using MudBlazor;
using MudBlazor.Services;

namespace Test.Monica.UI.UIModuleSystem;

internal sealed class ModuleSystemWorkbenchUiTestContext : BunitContext
{
    internal IRenderedComponent<MudDialogProvider> DialogProvider { get; }

    internal ModuleSystemWorkbenchUiTestContext(
        IStringLocalizer<ModuleSystemResource>? moduleSystemLocalizer = null,
        Action<IServiceCollection>? configureServices = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddOptions();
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
        Services.AddScoped<PageAccessEvaluator>();

        _ = Render<MudPopoverProvider>();
        DialogProvider = Render<MudDialogProvider>();
    }
}
