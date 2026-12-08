using Microsoft.AspNetCore.Builder;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Test.Monica.OpenTelemetry.Support;

namespace Test.Monica.OpenTelemetry.UI.Support;

internal sealed class OpenTelemetryUiTestApplicationFactory : OpenTelemetryTestApplicationFactory
{
    protected override void ConfigureHost(WebApplicationBuilder builder)
    {
        builder.Environment.ApplicationName = typeof(ModuleOpenTelemetryUI).Assembly.GetName().Name!;
    }

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        base.ConfigureMonica(builder);
        builder.AddOpenTelemetryUI();
    }
}
