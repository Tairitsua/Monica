using Monica.Core.Identity;
using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Localization.Abstractions;
using Monica.Core.UI.Localization;
using Monica.Testing.Localization;
using Monica.UI.Hosting;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.UI.Shell.Support;
using NSubstitute;
using Test.Monica.UI.Shell.Support;

namespace Test.Monica.UI.UISystemInfo;

internal sealed class SystemInfoUiTestContext : BunitContext
{
    internal IRenderedComponent<MoDialogOutlet> DialogOutlet { get; }

    internal SystemInfoUiTestContext(
        IStringLocalizer<SystemInfoResource>? localizer = null,
        Action<IServiceCollection>? configureServices = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<MoDialogs>();
        Services.AddScoped<UIBrowserLifetime>();
        Services.AddScoped<MoNotifications>();
        Services.AddPagePermissions();
        Services.AddOptions();
        var pages = TestPagePermissions.Registry();
        ConsoleCategories.Register(pages);
        pages.Seal();
        Services.AddSingleton<IPageCatalog>(pages);
        Services.AddSingleton(Substitute.For<ILocalizationCatalog>());
        Services.AddCallerIdentity();
        Services.AddAuthorizationCore();
        Services.AddScoped<IPageAccess, PageAccessEvaluator>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton(localizer ?? new EchoStringLocalizer<SystemInfoResource>());
        Services.AddSingleton<IStringLocalizer<SharedResource>, EchoStringLocalizer<SharedResource>>();
        configureServices?.Invoke(Services);
        SetRendererInfo(new RendererInfo("Server", true));
        DialogOutlet = Render<MoDialogOutlet>();
    }
}

internal sealed class SystemInfoCultureScope : IDisposable
{
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _originalUiCulture = CultureInfo.CurrentUICulture;

    internal SystemInfoCultureScope(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _originalCulture;
        CultureInfo.CurrentUICulture = _originalUiCulture;
    }
}
