using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.UI.Pages;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Pages;
using Monica.UI.Shell.Support;
using Monica.UI.UIDiffHighlight.Abstractions;
using Monica.Utilities.UI.Pages;
using ShellOnly.UI;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class WorkbenchCompositionTests
{
    private static readonly string[] DiffRoutes = ["/diff-highlight", "/diff-highlight/statistics", "/diff-highlight/identical"];

    [Fact]
    public async Task ShellOnly_WhenMinimalApisAreEnabled_ShouldRenderWithoutHomeOrDiffEndpoints()
    {
        var token = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(WorkbenchCompositionTests).Assembly.GetName().Name,
            EnvironmentName = "Testing"
        });
        builder.WebHost.UseTestServer();
        await using var host = ShellHost.Build(builder);
        await host.StartAsync(token);
        await using var scope = host.Services.CreateAsyncScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<ShellHomeResolver>().ResolveHomeHrefAsync(token));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IDiffHighlight>());
        using var client = host.GetTestClient();
        var document = await client.GetStringAsync(ErrorPage.PAGE_URL, token);
        Assert.Contains("aria-label=\"Shell-only host\"", document);
        AssertNoDiffEndpoints(host.Services);
    }

    [Fact]
    public async Task AddSystemInfoUI_WhenEnabled_ShouldContributeTheDefaultHome()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new Factory(builder =>
        {
            builder.AddAuthorization(auth => auth.For(SystemInfoPermissions.View).AllowAnonymous());
            builder.AddUIShell();
            builder.AddSystemInfoUI();
        }).CreateAsync(cancellationToken: token);
        await using var scope = host.CreateScope(token);
        Assert.Equal(UISystemInfoPage.PAGE_URL, await scope.Resolve<ShellHomeResolver>().ResolveHomeHrefAsync(token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddDiffHighlightUI_ShouldServeThePageAndHonorEndpointPolicy(bool enableApi)
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new Factory(builder =>
        {
            builder.AddAuthorization(auth => auth.For(DiffHighlightPermissions.View).AllowAnonymous());
            builder.AddDiffHighlightUI(options => options.EnableMinimalApi = enableApi);
        })
            .CreateAsync(cancellationToken: token);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var page = await client.GetAsync(DiffHighlightPage.DIFF_HIGHLIGHT_URL, token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        if (!enableApi)
        {
            AssertNoDiffEndpoints(host.Services);
            return;
        }

        foreach (var route in DiffRoutes)
        {
            using var response = await client.PostAsJsonAsync(route, new { oldText = "old", newText = "new" }, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static void AssertNoDiffEndpoints(IServiceProvider services) =>
        Assert.DoesNotContain(services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            endpoint => DiffRoutes.Contains(endpoint.RoutePattern.RawText));

    private sealed class Factory(Action<IMonicaBuilder> configure) : MonicaTestApplicationFactory<WorkbenchCompositionTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) =>
            builder.Environment.ApplicationName = typeof(WorkbenchCompositionTests).Assembly.GetName().Name!;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            configure(builder);
        }
    }
}
