using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Identity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using Xunit;

namespace Test.Monica.Authority.Authorization;

public sealed class PermissionKernelTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static ClaimsPrincipal User => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader")], "test"));

    [Theory]
    [InlineData("Development", 1)]
    [InlineData("Production", 0)]
    public async Task Start_WhenUnconfigured_ShouldFailClosedAndWarnOnlyOncePerDevelopmentGroup(string environment, int expected)
    {
        var logs = new Warnings();
        var factory = new PermissionFactory(a =>
        {
            a.AddPermissions("Explicit", PermissionScope.Operational, p => p.Read("Separate"));
            a.ForGroup("Explicit").Deny();
            a.ForGroup(ExecutionPipelinePermissions.Group).Deny();
        }, builder =>
        {
            builder.Environment.EnvironmentName = environment;
            builder.Services.AddSingleton<IHostEnvironment>(builder.Environment);
            builder.Logging.AddProvider(logs);
        });
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var authorizer = scope.Resolve<IPermissionAuthorizer>();
        var decision = await authorizer.AuthorizeAsync("view", ct: Token);
        Assert.Equal("Unconfigured", decision.ReasonCode);
        Assert.Equal(ResultStatus.Unauthorized, decision.ToFailure().Status);
        var denied = await authorizer.AuthorizeAsync(User, "View", ct: Token);
        Assert.Equal(ResultStatus.Forbidden, denied.ToFailure<int>().Status);
        Assert.DoesNotContain("Unconfigured", denied.ToFailure().Message);
        var warnings = logs.Messages.Where(s => s.Contains("monica.AddAuthorization")).ToArray();
        Assert.Equal(expected, warnings.Length);
        Assert.All(warnings, message => Assert.Contains("Sample", message));
    }

    [Fact]
    public async Task AuthorizeAsync_WhenAnonymousIsExplicitlyDenied_ShouldReturnForbiddenWithReason()
    {
        await using var app = await new PermissionFactory(a => a.For("View").Deny("DemoReadOnly"))
            .CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var decision = await scope.Resolve<IPermissionAuthorizer>().AuthorizeAsync("View", ct: Token);
        Assert.False(decision.IsAllowed);
        Assert.Equal(PermissionFailureKind.Forbidden, decision.FailureKind);
        Assert.Equal(ResultStatus.Forbidden, decision.ToFailure().Status);
        Assert.Equal("DemoReadOnly", decision.ReasonCode);
        Assert.DoesNotContain("DemoReadOnly", decision.ToFailure().Message);
    }

    [Fact]
    public async Task EvaluateAvailabilityAsync_WhenResourceCannotChangeDenial_ShouldKeepThePolicyReason()
    {
        await using var app = await new PermissionFactory(a =>
        {
            a.For("Required").Deny("DemoReadOnly");
            a.AddPermissions("Other", PermissionScope.Application, p => p.Write("Owned").RequiresResource<string>());
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var authorizer = scope.Resolve<IPermissionAuthorizer>();
        foreach (var (permission, reason) in new[] { ("Required", "DemoReadOnly"), ("Owned", "Unconfigured") })
        {
            Assert.Equal(PermissionAvailability.Denied, await authorizer.EvaluateAvailabilityAsync(permission, ct: Token));
            Assert.Equal(reason, (await authorizer.AuthorizeAsync(permission, ct: Token)).ReasonCode);
            Assert.Equal(reason, (await authorizer.AuthorizeAsync(permission, "mine", Token)).ReasonCode);
        }
    }

    [Fact]
    public async Task Compile_WhenSeveralTiersMatch_ShouldUseOneWinnerAndKeepDenialsAbsolute()
    {
        var evaluations = 0;
        await using var app = await new PermissionFactory(a =>
        {
            a.AddPermissions("Other", PermissionScope.Operational, p => p.Write("Delete", PermissionTraits.Destructive));
            a.ForOperational().Deny("Guardrail");
            a.For("Delete").AllowAnonymous();
            a.ForApplication().RequireGrant().AddRequirement(new AssertionRequirement(_ => false));
            a.ForApplication().Where(p => { evaluations++; return p.Effect == PermissionEffect.Read; }).RequireAuthenticated();
            a.ForGroup("app").RequireGrant();
            a.For("app.view").AllowAnonymous();
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var catalog = scope.Resolve<IPermissionCatalog>();
        Assert.Equal("View", catalog.GetRequired("VIEW").Name);
        Assert.False(catalog.TryGet("Unknown", out _));
        Assert.Throws<InvalidOperationException>(() => catalog.GetRequired("Unknown"));
        Assert.Equal(PermissionRuleKind.Grant, catalog.GetPolicy("App.Update").RuleKind);
        Assert.Equal(PermissionRuleKind.AllowAnonymous, catalog.GetPolicy("App.View").RuleKind);
        Assert.Equal("Guardrail", catalog.GetPolicy("Delete").ReasonCode);
        var compiled = evaluations;
        Assert.True(compiled > 0);
        var decisions = await scope.Resolve<IPermissionAuthorizer>().AuthorizeBatchAsync(["Delete", "APP.View", "App.View"], Token);
        Assert.Equal(2, decisions.Count);
        Assert.True(decisions["App.View"].IsAllowed);
        Assert.False(decisions["Delete"].IsAllowed);
        Assert.Equal(compiled, evaluations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grant_WhenMultipleHandlersParticipate_ShouldUseNativeOrAndMandatoryResourceChecks(bool grant)
    {
        var factory = new PermissionFactory(a =>
        {
            a.For("View").RequireGrant();
            a.For("Optional").RequireGrant().AddResourceRequirement<string>(
                _ => new AssertionRequirement(c => Equals(c.Resource, "mine")));
            a.For("Required").AllowAnonymous();
        }, builder =>
        {
            builder.Services.AddSingleton<IAuthorizationHandler>(new GrantHandler(false));
            if (grant) builder.Services.AddSingleton<IAuthorizationHandler>(new GrantHandler(true));
        });
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var authorizer = scope.Resolve<IPermissionAuthorizer>();
        var native = scope.Resolve<IAuthorizationService>();
        var catalog = scope.Resolve<IPermissionCatalog>();
        var user = User;
        using var lease = scope.Resolve<CallerPrincipalScope>().Use(user);
        Assert.Equal(grant, (await authorizer.AuthorizeAsync("View", ct: Token)).IsAllowed);
        Assert.Equal(grant, (await authorizer.AuthorizeAsync("Optional", "mine", Token)).IsAllowed);
        Assert.False((await authorizer.AuthorizeAsync("Optional", "theirs", Token)).IsAllowed);
        Assert.Equal(PermissionResourceMode.Supported, catalog.GetRequired("Optional").ResourceMode);
        foreach (var name in new[] { "Required", "Optional" })
        {
            Assert.Equal(PermissionResourceMode.Required, catalog.GetPolicy(name).EffectiveResourceMode);
            Assert.Equal(PermissionAvailability.RequiresResource, await authorizer.EvaluateAvailabilityAsync(name, ct: Token));
            foreach (var resource in new object?[] { null, 42 })
            {
                Assert.Equal(PermissionFailureKind.Forbidden, (await authorizer.AuthorizeAsync(name, resource, Token)).FailureKind);
                Assert.False((await native.AuthorizeAsync(user, resource, PermissionPolicyNames.For(name))).Succeeded);
            }
        }
        Assert.True((await native.AuthorizeAsync(user, "mine", PermissionPolicyNames.For("Required"))).Succeeded);
        Assert.Equal(PermissionAvailability.Allowed, await authorizer.EvaluateAvailabilityAsync("Required", "mine", Token));
    }

    [Fact]
    public async Task Grant_WhenNoHandlerExists_ShouldDenyAuthenticatedCaller()
    {
        await using var app = await new PermissionFactory(a => a.For("View").RequireGrant()).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        Assert.Equal(PermissionFailureKind.Forbidden,
            (await scope.Resolve<IPermissionAuthorizer>().AuthorizeAsync(User, "View", ct: Token)).FailureKind);
    }

    [Theory]
    [InlineData("duplicate", "declarations")]
    [InlineData("conflict", "Conflicting authorization rules")]
    [InlineData("missing", "missing")]
    [InlineData("reserved", "monica:perm:")]
    [InlineData("scheme", "authentication schemes")]
    [InlineData("incompatible", "Optional")]
    [InlineData("none", "View")]
    [InlineData("provider", "cannot resolve")]
    [InlineData("fallback-provider", "cannot resolve")]
    public async Task Start_WhenRuleOrProviderIsInvalid_ShouldFailBeforeRequests(string scenario, string expected)
    {
        var factory = new PermissionFactory(a =>
        {
            switch (scenario)
            {
                case "duplicate": a.AddPermissions("Other", PermissionScope.Application, p => p.Read("VIEW")); break;
                case "conflict": a.For("View").RequireGrant(); a.For("VIEW").RequireAuthenticated(); break;
                case "missing": a.For("View").RequirePolicy("missing"); break;
                case "reserved": a.For("View").RequirePolicy("monica:perm:Optional"); break;
                case "scheme": a.For("View").RequirePolicy("http"); break;
                case "incompatible": a.For("Optional").RequireGrant().AddResourceRequirement<int>(new AssertionRequirement(_ => true)); break;
                case "none": a.For("View").RequireGrant().AddResourceRequirement<string>(new AssertionRequirement(_ => true)); break;
            }
        }, builder =>
        {
            builder.Services.AddAuthorization(options => options.AddPolicy("http", policy =>
                policy.AddAuthenticationSchemes("explicit").RequireAuthenticatedUser()));
            if (scenario is "provider" or "fallback-provider")
            {
                var provider = Substitute.For<IAuthorizationPolicyProvider>();
                if (scenario == "fallback-provider")
                    provider.GetPolicyAsync(Arg.Any<string>()).Returns(new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build());
                builder.Services.AddSingleton(provider);
            }
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => factory.CreateAsync(cancellationToken: Token));
        Assert.Contains(expected, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Resolve_WhenAnonymousScopeOverridesHttp_ShouldRestoreClonedIdentityAndNeverReadThreadIdentity()
    {
        await using var app = await new PermissionFactory().CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var caller = scope.Resolve<ICallerPrincipalResolver>();
        var http = scope.Resolve<IHttpContextAccessor>();
        var principal = scope.Resolve<CallerPrincipalScope>();
        var ambient = Thread.CurrentPrincipal;
        try
        {
            Thread.CurrentPrincipal = User;
            Assert.False((await caller.GetPrincipalAsync(Token)).Identity!.IsAuthenticated);
            http.HttpContext = new DefaultHttpContext { User = User };
            Assert.True(caller.Principal.Identity!.IsAuthenticated);
            var original = User;
            using (principal.Use(original))
            {
                ((ClaimsIdentity)original.Identity!).AddClaim(new Claim("late", "added"));
                Assert.Null(caller.Principal.FindFirst("late"));
                using (principal.Use(new ClaimsPrincipal(new ClaimsIdentity())))
                    Assert.False((await caller.GetPrincipalAsync(Token)).Identity!.IsAuthenticated);
                Assert.Equal("reader", caller.Principal.Identity!.Name);
            }
            Assert.Same(http.HttpContext.User, caller.Principal);
        }
        finally { http.HttpContext = null; Thread.CurrentPrincipal = ambient; }
    }

    [Fact]
    public async Task Configure_WhenHostSuppliesNativeServices_ShouldPreserveAllRegistrations()
    {
        var service = Substitute.For<IAuthorizationService>();
        var handler = new GrantHandler(true);
        var middleware = Substitute.For<IAuthorizationMiddlewareResultHandler>();
        await using var app = await new PermissionFactory(host: builder =>
        {
            builder.Services.AddSingleton(service);
            builder.Services.AddSingleton<IAuthorizationHandler>(handler);
            builder.Services.AddSingleton(middleware);
        }).CreateAsync(cancellationToken: Token);
        Assert.Same(service, app.Services.GetRequiredService<IAuthorizationService>());
        Assert.Contains(handler, app.Services.GetServices<IAuthorizationHandler>());
        Assert.Same(middleware, app.Services.GetRequiredService<IAuthorizationMiddlewareResultHandler>());
    }

    [Fact]
    public async Task Start_WhenWorkerUsesApplication_ShouldAuthorizeWithoutHttpOrJwt()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            monica.AddApplication();
            monica.AddExceptionHandling();
            monica.AddAuthorization(options =>
            {
                options.AddPermissions("Worker", PermissionScope.Application, p => p.Execute("Run"));
                options.For("Run").AllowAnonymous();
            });
        });
        using var host = builder.Build();
        await host.StartAsync(Token);
        await using var scope = host.Services.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IExceptionHandlerService>());
        var user = scope.ServiceProvider.GetRequiredService<global::Monica.Authority.Identity.Abstractions.ICurrentUser>();
        Assert.False(user.ClaimsPrincipal.Identity!.IsAuthenticated);
        Assert.True((await scope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>().AuthorizeAsync("Run", ct: Token)).IsAllowed);
        Assert.Null(scope.ServiceProvider.GetService<global::Monica.Authority.Authentication.Abstractions.IJwtAuthManager>());
        await host.StopAsync(Token);
    }

    [Fact]
    public void ApplicationAndWebApiAssemblies_ShouldNotReferenceMonicaAuthority()
    {
        Assert.DoesNotContain(
            typeof(ModuleApplication).Assembly.GetReferencedAssemblies(),
            assembly => string.Equals(assembly.Name, "Monica.Authority", StringComparison.Ordinal));
        Assert.DoesNotContain(
            typeof(ModuleWebApi).Assembly.GetReferencedAssemblies(),
            assembly => string.Equals(assembly.Name, "Monica.Authority", StringComparison.Ordinal));
        Assert.Equal(
            typeof(global::Monica.Authority.Identity.Abstractions.ICurrentUser).Assembly,
            typeof(global::Monica.Authority.Identity.Services.CurrentUser).Assembly);
    }

    private sealed class GrantHandler(bool grant) : AuthorizationHandler<PermissionGrantRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionGrantRequirement requirement)
        {
            if (grant) context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        internal ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level == LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) Messages.Enqueue(formatter(state, exception));
        }
        public void Dispose() { }
    }
}

internal sealed class PermissionFactory(Action<ModuleAuthorizationOption>? rules = null,
    Action<WebApplicationBuilder>? host = null, Action<WebApplication>? map = null)
    : MonicaTestApplicationFactory<PermissionKernelTests>
{
    protected override Func<Type, bool> FilterDiscoveredType => TestTypeDiscovery.InNamespace("Test.Monica.Authority");
    protected override void ConfigureHost(WebApplicationBuilder builder) => host?.Invoke(builder);

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        builder.AddAuthorization(a =>
        {
            a.AddPermissions("Sample", PermissionScope.Operational, p =>
            {
                p.Read("View");
                p.Execute("Optional").SupportsResource<string>();
                p.Write("Required").RequiresResource<string>();
            });
            a.AddPermissions("App", PermissionScope.Application, p =>
            {
                p.Read("App.View");
                p.Write("App.Update");
            });
            rules?.Invoke(a);
        }).ConfigureEndpoints(context => map?.Invoke(context.RequireWebApplication()));
    }
}
