using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.WebApi.Swagger.Abstractions;
using Xunit;

namespace Test.Monica.Web.WebApi.Swagger;

public sealed class SwaggerEndpointAccessTests
{
    [Theory]
    [InlineData(null, true, true, 200)]
    [InlineData("missing", false, true, 401)]
    [InlineData("missing", true, true, 403)]
    [InlineData("ops", true, true, 200)]
    [InlineData("ops", true, false, 403)]
    public async Task OpenApi_WhenHeadlessPolicyAndAuthorizersAreConfigured_ShouldRequireEveryCheck(
        string? policy, bool authenticated, bool allow, int expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new Factory(policy, allow).CreateAsync(cancellationToken: ct);
        var server = (TestServer)host.Services.GetRequiredService<IServer>();
        var response = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Path = "/swagger/v1/swagger.json";
            context.User = authenticated ? new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator")], "test"))
                : new ClaimsPrincipal(new ClaimsIdentity());
        }, ct);
        Assert.Equal(expected, response.Response.StatusCode);
    }

    private sealed class Factory(string? policy, bool allow) : MonicaTestApplicationFactory<SwaggerEndpointAccessTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddAuthorization(options => options.AddPolicy("ops", value => value.RequireAuthenticatedUser()));
            builder.Services.AddSingleton<ISwaggerEndpointAccessAuthorizer>(new FixedAuthorizer(true));
            builder.Services.AddSingleton<ISwaggerEndpointAccessAuthorizer>(new FixedAuthorizer(allow));
        }

        protected override void ConfigureMonica(IMonicaBuilder builder) =>
            builder.AddSwagger(options => { options.DisableXmlDocumentation = true; options.AuthorizationPolicy = policy; });
    }

    private sealed class FixedAuthorizer(bool allow) : ISwaggerEndpointAccessAuthorizer
    {
        public Task<bool> IsAuthorizedAsync(HttpContext httpContext, CancellationToken cancellationToken = default) => Task.FromResult(allow);
    }
}

