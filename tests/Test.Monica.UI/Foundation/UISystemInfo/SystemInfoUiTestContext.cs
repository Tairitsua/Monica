using Test.Monica.UI.Shell.Support;
using System.Globalization;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Localization.Abstractions;
using Monica.Testing.Localization;
using Monica.Core.UI.Localization;
using Monica.UI.Localization;
using Monica.UI.Shell.Support;
using MudBlazor;
using MudBlazor.Services;
using NSubstitute;

namespace Test.Monica.UI.UISystemInfo;

internal sealed class SystemInfoUiTestContext : BunitContext
{
    internal IRenderedComponent<MudPopoverProvider> PopoverProvider { get; }
    internal IRenderedComponent<MudDialogProvider> DialogProvider { get; }

    internal SystemInfoUiTestContext(
        IStringLocalizer<SystemInfoResource>? localizer = null,
        Action<IServiceCollection>? configureServices = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddPagePermissions();
        Services.AddOptions();
        var pages = new PageRegistry();
        ConsoleCategories.Register(pages);
        pages.Seal();
        Services.AddSingleton<IPageCatalog>(pages);
        Services.AddSingleton(Substitute.For<ILocalizationCatalog>());
        Services.AddScoped<PageAccessEvaluator>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton(localizer ?? new EchoStringLocalizer<SystemInfoResource>());
        Services.AddSingleton<IStringLocalizer<SharedResource>, EchoStringLocalizer<SharedResource>>();
        configureServices?.Invoke(Services);
        PopoverProvider = Render<MudPopoverProvider>();
        DialogProvider = Render<MudDialogProvider>();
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
