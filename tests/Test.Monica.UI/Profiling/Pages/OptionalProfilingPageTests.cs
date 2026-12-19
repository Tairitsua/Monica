using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Profiling.UI.Localization;
using Monica.Profiling.UI.Pages;
using Monica.Testing.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.Profiling.Pages;

public sealed class OptionalProfilingPageTests
{
    [Fact]
    public void MemoryAnalysis_WhenOwningModuleIsDisabled_ShouldRenderUnavailableState()
    {
        using var context = CreateContext();

        var page = context.Render<MemoryDiagnosticsPage>();

        page.Find("[data-testid='profiling-module-unavailable']")
            .GetAttribute("role").Should().Be("status");
        page.Markup.Should().Contain("Unavailable:MemoryAnalysis:Title");
        page.Markup.Should().Contain("Unavailable:MemoryAnalysis:Description");
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.Services.AddScoped<MoNotifications>();
        context.Services.AddSingleton<global::Monica.Core.IMonicaApplicationOptions>(
            new global::Monica.Core.MonicaApplicationOptions { AppId = "profiling-test" });
        context.Services.AddOptions<global::Monica.Modules.ModuleUIConsoleOption>();
        context.Services.AddOptions<global::Monica.Modules.ModuleClockOption>();
        context.Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        context.Services.AddSingleton<IStringLocalizer<MemoryAnalysisResource>,
            EchoStringLocalizer<MemoryAnalysisResource>>();
        context.Services.AddSingleton<IStringLocalizer<ProfilingResource>,
            EchoStringLocalizer<ProfilingResource>>();
        return context;
    }
}
