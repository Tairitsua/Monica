using Monica.Core.Identity;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.Modules;
using Monica.Testing.Localization;
using Monica.UI.Hosting;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.UI.Shell.Support;
using Test.Monica.UI.Shell.Support;

namespace Test.Monica.UI.ModuleSystem;

internal sealed class ModuleSystemWorkbenchUiTestContext : BunitContext
{
    internal ModuleSystemWorkbenchUiTestContext(
        IStringLocalizer<ModuleSystemResource>? moduleSystemLocalizer = null,
        Action<IServiceCollection>? configureServices = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Monica.Core.UI/js/module-cost-map.js")
            .SetupVoid("mount", _ => true).SetVoidResult();
        JSInterop.SetupModule("MoHost.module", ["./_content/Monica.Core.UI/js/module-dependency-graph.js"])
            .SetupModule("createGraph", _ => true).Mode = JSRuntimeMode.Loose;
        Services.AddScoped<MoDialogs>();
        Services.AddScoped<MoNotifications>();
        Services.AddOptions();
        Services.AddScoped<UIBrowserLifetime>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<ModuleSystemResource>>(
            moduleSystemLocalizer ?? new EchoStringLocalizer<ModuleSystemResource>());
        Services.AddSingleton<IStringLocalizer<SharedResource>>(new EchoStringLocalizer<SharedResource>());
        configureServices?.Invoke(Services);

        var pages = TestPagePermissions.Registry([ModuleSystemPermissions.View, ModuleSystemPermissions.ViewCatalog]);
        ConsoleCategories.Register(pages);
        pages.AddPage<ModuleSystemPage>(new()
        {
            Title = UIRegistryText.Literal("Module system"),
            PrimaryRoute = WorkbenchRoutes.Modules,
            RequiredPermissions = [ModuleSystemPermissions.View]
        });
        pages.AddPage<ModuleSystemCatalogPage>(new()
        {
            Title = UIRegistryText.Literal("Module catalog"),
            RequiredPermissions = [ModuleSystemPermissions.ViewCatalog]
        });
        pages.Seal();
        Services.AddSingleton<IPageCatalog>(pages);
        Services.AddCallerIdentity();
        Services.AddAuthorizationCore();
        Services.AddScoped<IPageAccess, PageAccessEvaluator>();
        SetRendererInfo(new RendererInfo("Server", true));
    }
}
