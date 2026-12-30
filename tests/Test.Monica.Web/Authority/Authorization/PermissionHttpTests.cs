using Monica.Core.Modularity;
using Microsoft.AspNetCore.Routing;
using Monica.Authority.Authentication.Abstractions;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Testing.Time;
using Xunit;

namespace Test.Monica.Authority.Authorization;

public sealed class PermissionHttpTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static TestServer Server(MonicaTestApplication app) => (TestServer)app.Services.GetRequiredService<IServer>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_WhenModuleOmitsAccessContract_ShouldRejectGroupedEndpoint(bool registerAuthorization)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new UncontractedFactory(registerAuthorization).CreateAsync(cancellationToken: Token));

        Assert.Contains("/uncontracted-module", failure.Message);
        Assert.Contains("no explicit access contract", failure.Message);
    }

    [Fact]
    public async Task Start_WhenHostMapsAnOrdinaryRoute_ShouldLeaveItOutsideOperationalValidation()
    {
        await using var app = await new PermissionFactory(map: web => web.MapGet("/custom", () => "ok"))
            .CreateAsync(cancellationToken: Token);
        var route = Assert.Single(app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == "/custom");
        Assert.Null(route.Metadata.GetMetadata<OperationalAccessContract>());
        using var client = Server(app).CreateClient();
        Assert.Equal("ok", await client.GetStringAsync("/custom", Token));
    }

    private sealed class UncontractedFactory(bool registerAuthorization) : MonicaTestApplicationFactory<PermissionHttpTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            if (registerAuthorization) builder.AddAuthorization();
            builder.AddModule<UncontractedModule, UncontractedOptions>();
        }
    }

    private sealed class UncontractedModule : MonicaModule<UncontractedOptions>, IWebHostRequiredModule
    {
        public override void ConfigureEndpoints(WebModuleContext<UncontractedOptions> context) =>
            UseEndpoints(context, routes => routes.MapGet("/uncontracted-module", () => "unexpected"));
    }

    private sealed class UncontractedOptions : ModuleOptions<UncontractedModule>;

    [Theory]
    [InlineData(false, 401)]
    [InlineData(true, 403)]
    public async Task Request_WhenNoAuthenticationSchemeExists_ShouldUseHttpStatusWithoutLeakingPolicyDetails(bool authenticated, int expected)
    {
        await using var app = await new PermissionFactory(a =>
        {
            a.For("View").AllowAnonymous();
            a.For("App.View").Deny("PrivateRule");
        }, map: web =>
        {
            web.MapGet("/open", () => "open").RequirePermission("View");
            web.MapGet("/restricted", () => "bad").RequirePermission("App.View");
            web.MapGet("/envelope", () => "bad").WithMonicaEndpoint().RequirePermission("App.View");
        }).CreateAsync(cancellationToken: Token);
        var server = Server(app);
        using var client = server.CreateClient();
        Assert.Equal("open", await client.GetStringAsync("/open", Token));
        var response = await server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Path = "/restricted";
            if (authenticated) context.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
        }, Token);
        Assert.Equal(expected, response.Response.StatusCode);
        using var envelope = await client.GetAsync("/envelope", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, envelope.StatusCode);
        var body = await envelope.Content.ReadAsStringAsync(Token);
        Assert.Contains("401", body);
        Assert.DoesNotContain("PrivateRule", body);
        Assert.DoesNotContain("monica:perm:", body);
    }

    [Theory]
    [InlineData(true, ResultErrorCodes.AccessTokenExpired)]
    [InlineData(false, ResultErrorCodes.Unauthorized)]
    public async Task Request_WhenBearerAuthenticationFails_ShouldPreserveTokenFailure(bool expired, string code)
    {
        await using var app = await new JwtFactory(expired).CreateAsync(cancellationToken: Token);
        using var client = Server(app).CreateClient();
        var value = expired
            ? app.Services.GetRequiredService<IAccessTokenIssuer>().Issue([]).Token
            : "invalid-token";
        client.DefaultRequestHeaders.Authorization = new("Bearer", value);
        using var response = await client.GetAsync("/jwt", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Contains(code, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task Request_WhenHostEnrichesAuthenticatedIdentity_ShouldAuthorizeWithEnrichedClaims()
    {
        await using var app = await new JwtFactory().CreateAsync(cancellationToken: Token);
        using var client = Server(app).CreateClient();
        client.DefaultRequestHeaders.Add("Origin", JwtFactory.Origin);

        using var denied = await client.GetAsync("/tenant", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(JwtFactory.Origin, Assert.Single(denied.Headers.GetValues("Access-Control-Allow-Origin")));

        var token = app.Services.GetRequiredService<IAccessTokenIssuer>().Issue([]).Token;
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.Equal("orders", await client.GetStringAsync("/tenant", Token));
    }

    private sealed class JwtFactory(bool expired = false) : MonicaTestApplicationFactory<PermissionHttpTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => TestTypeDiscovery.InNamespace("Test.Monica.Authority");

        public const string Origin = "https://frontend.example";

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            if (expired) builder.Services.AddSingleton<TimeProvider>(new ControllableTimeProvider(DateTimeOffset.UtcNow.AddDays(-1)));
            builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.WithOrigins(Origin)));
            builder.Services.AddAuthorization(options => options.AddPolicy("tenant",
                policy => policy.RequireClaim("tenant", "orders")));
        }

        protected override void ConfigureApplication(WebApplication app)
        {
            app.UseMonica(pipeline =>
            {
                pipeline.AfterRouting(http => http.UseCors());
                pipeline.BeforeAuthorization(http => http.Use((context, next) =>
                {
                    if (context.User.Identity is ClaimsIdentity { IsAuthenticated: true } identity)
                        identity.AddClaim(new Claim("tenant", "orders"));
                    return next(context);
                }));
            });
            app.MapMonica();
            app.MapGet("/tenant", (ClaimsPrincipal user) => user.FindFirst("tenant")!.Value)
                .RequireAuthorization("tenant");
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(a =>
            {
                a.AddPermissions("Sample", PermissionScope.Application, p => p.Read("Jwt.View"));
                a.For("Jwt.View").RequireAuthenticated();
            }).ConfigureEndpoints(context => context.RequireWebApplication().MapGet("/jwt", () => "bad")
                .WithMonicaEndpoint().RequirePermission("Jwt.View"));
            builder.AddAuthentication(options => options.Secret = "host-owned-signing-secret-used-only-by-tests");
        }
    }

    [Fact]
    public async Task Request_WhenExplicitSchemeDoesNotExist_ShouldPreserveNativeConfigurationError()
    {
        await using var app = await new PermissionFactory(host: builder =>
        {
            builder.Services.AddAuthentication();
            builder.Services.AddAuthorization(options => options.AddPolicy("explicit",
                policy => policy.AddAuthenticationSchemes("missing").RequireAuthenticatedUser()));
        }, map: web => web.MapGet("/bad", () => "bad").RequireAuthorization("explicit"))
            .CreateAsync(cancellationToken: Token);
        using var client = Server(app).CreateClient();
        using var response = await client.GetAsync("/bad", Token);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Request_WhenDefaultChallengeExists_ShouldPreserveHeaderRedirectAndNonemptyBody()
    {
        await using var app = await new PermissionFactory(a => a.For("View").RequireAuthenticated(),
            host: builder => builder.Services.AddAuthentication("test")
                .AddScheme<AuthenticationSchemeOptions, TestChallenge>("test", _ => { }),
            map: web => web.MapGet("/{kind}", () => "bad").WithMonicaEndpoint().RequirePermission("View"))
            .CreateAsync(cancellationToken: Token);
        using var client = Server(app).CreateClient();
        using var challenge = await client.GetAsync("/api", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal("Test", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
        Assert.Contains("401", await challenge.Content.ReadAsStringAsync(Token));
        using var redirect = await client.GetAsync("/redirect", Token);
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal("/login", redirect.Headers.Location!.OriginalString);
        using var body = await client.GetAsync("/custom", Token);
        Assert.Equal("custom challenge", await body.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("anonymous", "AllowAnonymous")]
    [InlineData("resource", "requires a resource")]
    [InlineData("elevated", "requires a resource")]
    [InlineData("missing", "no explicit access contract")]
    [InlineData("unknown", "Unknown Monica permission")]
    public async Task Start_WhenMappedAccessContractIsInvalid_ShouldRejectEndpoint(string scenario, string expected)
    {
        var factory = new PermissionFactory(a => a.For("Optional").RequireAuthenticated()
            .AddResourceRequirement<string>(new Microsoft.AspNetCore.Authorization.Infrastructure.AssertionRequirement(_ => true)),
            map: web =>
            {
                var route = web.MapGet("/bad", () => "bad").WithMetadata(new OperationalAccessContract());
                switch (scenario)
                {
                    case "anonymous": route.AllowAnonymous().RequirePermission("View"); break;
                    case "resource": route.RequirePermission("Required"); break;
                    case "elevated": route.RequirePermission("Optional"); break;
                    case "unknown": route.AuthorizeInFacade("NotDeclared"); break;
                }
            });
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => factory.CreateAsync(cancellationToken: Token));
        Assert.Contains(expected, failure.Message);
    }

    [Fact]
    public async Task Request_WhenFacadeOwnsResource_ShouldDeferUntilLoadedAndEnforceInsideBoundary()
    {
        await using var app = await new PermissionFactory(a => a.For("Required").AllowAnonymous()
            .AddResourceRequirement<string>(new Microsoft.AspNetCore.Authorization.Infrastructure.AssertionRequirement(c => Equals(c.Resource, "mine"))),
            map: web => web.MapGet("/resource/{key}", async (string key, IPermissionAuthorizer access, CancellationToken ct) =>
                (await access.AuthorizeAsync("Required", key, ct)).IsAllowed ? Results.Ok() : Results.StatusCode(403))
                .WithMetadata(new OperationalAccessContract()).AuthorizeInFacade("Required"))
            .CreateAsync(cancellationToken: Token);
        using var client = Server(app).CreateClient();
        using var mine = await client.GetAsync("/resource/mine", Token);
        using var other = await client.GetAsync("/resource/other", Token);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
    }

    private sealed class TestChallenge(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            if (Request.Path == "/redirect") Response.Redirect("/login");
            else
            {
                Response.StatusCode = 401;
                Response.Headers.WWWAuthenticate = "Test";
                if (Request.Path == "/custom") return Response.WriteAsync("custom challenge");
            }
            return Task.CompletedTask;
        }
    }
}
