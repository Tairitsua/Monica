using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp;

public sealed class McpHttpAuthorizationTests
{
    private const string POLICY = "McpClients";
    private const string USER_HEADER = "X-Mcp-Test-User";

    [Fact]
    public async Task StartingAsync_WhenHttpExposureHasNoAuthorizationChoice_ShouldFailStartup()
    {
        using var files = new FileChatStorageFixture();
        var factory = new McpTestApplicationFactory(files, [new TestMcpServer("operations")]);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken));

        failure.Message.Should().Contain("operations").And.Contain("RequireHttpAuthorization")
            .And.Contain("AllowAnonymousHttp");
    }

    [Fact]
    public async Task StartingAsync_WhenAllSkillHttpServersAreDisabled_ShouldNotRequireAuthorizationChoice()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, knowledgeBase: true);

        await using var application = await factory.CreateAsync(cancellationToken: ct);

        var exposure = application.Services.GetRequiredService<McpHostExposureState>();
        exposure.HttpEndpointsMapped.Should().BeTrue();
        exposure.GetRequiredSnapshot().HasExposedHttpServers.Should().BeFalse();
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        using var response = await McpTestApplicationFactory.InitializeAsync(http, "knowledge-base-lookup", ct);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequireHttpAuthorization_WhenRequestsReachAnExposedServer_ShouldEnforceSelectedPolicy(bool named)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, [new TestMcpServer("operations")],
            configureMcp: mcp =>
            {
                mcp.RequireHttpAuthorization(" " + POLICY + " ");
                if (!named)
                    mcp.RequireHttpAuthorization();
                ConfigureAuthorizationMiddleware(mcp);
            },
            configureHost: builder => ConfigureAuthorization(builder, fallback: false));

        await using var application = await factory.CreateAsync(cancellationToken: ct);
        var option = application.Services.GetRequiredService<IOptions<ModuleMcpOption>>().Value;
        option.HttpAuthorizationMode.Should().Be(McpHttpAuthorizationMode.RequireAuthorization);
        option.McpHttpAuthorizationPolicy.Should().Be(named ? POLICY : null);
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        using (var anonymous = await McpTestApplicationFactory.InitializeAsync(http, "operations", ct))
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        http.DefaultRequestHeaders.Add(USER_HEADER, "ordinary");
        using (var ordinary = await McpTestApplicationFactory.InitializeAsync(http, "operations", ct))
            ordinary.StatusCode.Should().Be(named ? HttpStatusCode.Forbidden : HttpStatusCode.OK);

        http.DefaultRequestHeaders.Remove(USER_HEADER);
        http.DefaultRequestHeaders.Add(USER_HEADER, "allowed");
        using var allowed = await McpTestApplicationFactory.InitializeAsync(http, "OPERATIONS", ct);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task StartingAsync_WhenNamedPolicyDoesNotExist_ShouldFailStartup()
    {
        using var files = new FileChatStorageFixture();
        var factory = new McpTestApplicationFactory(files, [new TestMcpServer("operations")],
            configureMcp: mcp =>
            {
                mcp.RequireHttpAuthorization("missing-policy");
                ConfigureAuthorizationMiddleware(mcp);
            },
            configureHost: builder => ConfigureAuthorization(builder, fallback: false));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken));

        failure.Message.Should().Contain("missing-policy").And.Contain("not found");
    }

    [Fact]
    public async Task AllowAnonymousHttp_WhenFallbackPolicyRequiresAuthentication_ShouldAllowRequestsAndLogExposedNames()
    {
        using var files = new FileChatStorageFixture();
        using var logs = new WarningLoggerProvider();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files,
            [new TestMcpServer("first"), new TestMcpServer("second")],
            configureMcp: mcp =>
            {
                mcp.RequireHttpAuthorization(POLICY).AllowAnonymousHttp();
                ConfigureAuthorizationMiddleware(mcp);
            },
            configureHost: builder =>
            {
                ConfigureAuthorization(builder, fallback: true);
                builder.Logging.AddProvider(logs);
            });

        await using var application = await factory.CreateAsync(cancellationToken: ct);

        var option = application.Services.GetRequiredService<IOptions<ModuleMcpOption>>().Value;
        option.HttpAuthorizationMode.Should().Be(McpHttpAuthorizationMode.AllowAnonymous);
        option.McpHttpAuthorizationPolicy.Should().BeNull();
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        using var response = await McpTestApplicationFactory.InitializeAsync(http, "first", ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        logs.Warnings.Should().Contain(message => message.Contains("Anonymous HTTP MCP", StringComparison.Ordinal)
            && message.Contains("first", StringComparison.Ordinal) && message.Contains("second", StringComparison.Ordinal));
    }

    private static void ConfigureAuthorization(WebApplicationBuilder builder, bool fallback)
    {
        builder.Services.AddAuthentication("mcp-test")
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("mcp-test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(POLICY, policy => policy.RequireAuthenticatedUser().RequireClaim("mcp", "allowed"));
            if (fallback)
                options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        });
    }

    private static void ConfigureAuthorizationMiddleware(ModuleRegistration<ModuleMcp, ModuleMcpOption> mcp)
    {
        mcp.ConfigureApplicationBuilder(context =>
        {
            context.ApplicationBuilder.UseAuthentication();
            context.ApplicationBuilder.UseAuthorization();
        }, ModuleWebStage.AfterRouting);
    }

    private sealed class HeaderAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[USER_HEADER].FirstOrDefault() is not { } user)
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, user), new Claim("mcp", user)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class WarningLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _warnings = new();
        public IReadOnlyCollection<string> Warnings => _warnings.ToArray();

        public ILogger CreateLogger(string categoryName) => new WarningLogger(_warnings);

        public void Dispose() { }

        private sealed class WarningLogger(ConcurrentQueue<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                    warnings.Enqueue(formatter(state, exception));
            }
        }
    }
}
