using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Shell.Support;
using Monica.UI.Shell.State;
using Monica.UI.Shared.Services;
using Monica.WebApi.UI.Pages;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Composition;

public sealed class SwaggerWorkbenchCompositionTests
{
    [Theory]
    [InlineData("Development", false, null, null, 401)]
    [InlineData("Production", false, null, null, 401)]
    [InlineData("Production", true, null, null, 403)]
    [InlineData("Production", true, "ops", null, 200)]
    [InlineData("Production", false, "ops", null, 401)]
    [InlineData("Production", true, "ops", "deny", 403)]
    public async Task OpenApi_WhenWorkbenchIsComposed_ShouldShareOnePermissionWithRawDocuments(
        string environment, bool authenticated, string? operational, string? headless, int expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = await new Factory(environment, operational, headless).CreateAsync(cancellationToken: ct);
        using var scope = application.Services.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<ShellState>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<MoTimeFormatter>());
        var catalog = application.Services.GetRequiredService<IPageCatalog>();
        var page = Assert.Single(catalog.GetRegisteredPages(), definition => definition.ComponentType == typeof(UISwaggerPage));
        Assert.Equal(["swagger", "swagger/{DocumentName}"], page.RouteTemplates);
        Assert.True(page.DefaultFocusMode);
        Assert.Equal([SwaggerPermissions.View], page.RequiredPermissions);
        var server = (TestServer)application.Services.GetRequiredService<IServer>();
        var result = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Path = "/swagger/v1/swagger.json";
            context.User = authenticated ? new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator")], "test"))
                : new ClaimsPrincipal(new ClaimsIdentity());
        }, ct);
        Assert.Equal(expected, result.Response.StatusCode);
    }

    [Fact]
    public async Task Root_WhenExplicitMappingEnabled_ShouldRedirectToAuthorizedHomeAndRespectPathBase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = await new Factory("Development", "anonymous", null, root: true, chrome: SwaggerUiChromeMode.Shell).CreateAsync(cancellationToken: ct);
        var pages = application.Services.GetRequiredService<IPageCatalog>().GetRegisteredPages();
        var page = Assert.Single(pages, definition => definition.ComponentType == typeof(UISwaggerPage));
        Assert.False(page.DefaultFocusMode);
        var server = (TestServer)application.Services.GetRequiredService<IServer>();
        var response = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Path = "/";
            context.Request.PathBase = "/mount";
        }, ct);
        Assert.Equal(302, response.Response.StatusCode);
        Assert.Equal("/mount/swagger", response.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task IndexRedirect_WhenMountedUnderPathBase_ShouldPreserveQuery()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = await new Factory("Development", "anonymous", null).CreateAsync(cancellationToken: ct);
        var server = (TestServer)application.Services.GetRequiredService<IServer>();
        var response = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Path = "/swagger/index.html";
            context.Request.PathBase = "/mount";
            context.Request.QueryString = new QueryString("?view=all");
        }, ct);
        Assert.Equal(302, response.Response.StatusCode);
        Assert.Equal("/mount/swagger?view=all", response.Response.Headers.Location.ToString());
    }

    private sealed class Factory(string environment, string? operational, string? headless, bool root = false, SwaggerUiChromeMode chrome = SwaggerUiChromeMode.Standalone)
        : MonicaTestApplicationFactory<SwaggerWorkbenchCompositionTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.EnvironmentName = environment;
            builder.Services.AddSingleton<IHostEnvironment>(builder.Environment);
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddAuthorization(options => options.AddPolicy("ops", policy => policy.RequireAuthenticatedUser()));
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddSwagger(options => options.DisableXmlDocumentation = true);
            builder.AddAuthorization(auth =>
            {
                if (operational == "anonymous") auth.For(SwaggerPermissions.View).AllowAnonymous();
                else if (operational is not null) auth.For(SwaggerPermissions.View).RequirePolicy(operational);
                if (headless == "deny") auth.ForOperational().Deny();
            });
            if (root) builder.AddUIShell().MapRootToHome();
            builder.AddSwaggerUI(options => options.ChromeMode = chrome);
        }
    }
}
