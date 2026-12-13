using Microsoft.AspNetCore.Builder;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

namespace ShellOnly.UI;

/// <summary>Composes the shared Shell and diff services with no workbench assembly references.</summary>
public static class ShellHost
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            monica.ConfigureModuleSystem(options =>
            {
                options.AutoAddMonicaHttpListener = false;
                options.EnableMinimalApiByDefault = true;
            });
            monica.AddUIShell(options => options.AppName = "Shell-only host");
            monica.AddDiffHighlight();
        });

        var application = builder.Build();
        application.UseMonica();
        application.MapMonica();
        return application;
    }
}
