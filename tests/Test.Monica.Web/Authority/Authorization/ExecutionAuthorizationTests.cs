using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Exceptions;
using Monica.Core.Authorization.Models;
using Monica.Core.Execution;
using Monica.Core.Execution.Mvc;
using Monica.Core.Identity;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Authority.Authorization;

public sealed class ExecutionAuthorizationTests
{
    [Theory]
    [InlineData(nameof(Protected.Open))]
    [InlineData(nameof(Protected.AnonymousPermission))]
    [InlineData(nameof(Protected.Unprotected))]
    public async Task ExecuteAsync_WhenAnonymousIsPermitted_ShouldReachTerminal(string method)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var result = await Run(scope.Resolve<IExecutionPipeline>(), typeof(Protected), method, ct);
        Assert.Equal(42, result);
    }

    [Theory]
    [InlineData(typeof(Protected), nameof(Protected.Restricted))]
    [InlineData(typeof(Protected), nameof(Protected.Unconfigured))]
    [InlineData(typeof(Protected), nameof(Protected.Standard))]
    [InlineData(typeof(ProtectedClass), null)]
    public async Task ExecuteAsync_WhenCallerIsAnonymous_ShouldStopNonBusinessExecution(Type type, string? method)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var error = await Assert.ThrowsAsync<AuthorizationException>(() => Run(scope.Resolve<IExecutionPipeline>(), type, method, ct));
        Assert.Equal(AuthorizationException.ExceptionType.NotLogin, error.Type);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAnonymousIsExplicitlyDenied_ShouldThrowPermissionDenied()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var error = await Assert.ThrowsAsync<AuthorizationException>(() =>
            Run(scope.Resolve<IExecutionPipeline>(), typeof(Protected), nameof(Protected.ReadOnly), ct));
        Assert.Equal(AuthorizationException.ExceptionType.PermissionDenied, error.Type);
    }

    [Fact]
    public async Task ExecuteAsync_WhenPolicyNeedsTarget_ShouldUseCallerScopeAndKeepNonMvcTargetInHttp()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var http = scope.Resolve<IHttpContextAccessor>();
        http.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity("http")) };
        try
        {
            var pipeline = scope.Resolve<IExecutionPipeline>();
            Assert.Equal(42, await Run(pipeline, typeof(Protected), nameof(Protected.WithTarget), ct));
            using var anonymous = scope.Resolve<CallerPrincipalScope>().Use(new ClaimsPrincipal(new ClaimsIdentity()));
            var error = await Assert.ThrowsAsync<AuthorizationException>(() => Run(pipeline, typeof(Protected), nameof(Protected.WithTarget), ct));
            Assert.Equal(AuthorizationException.ExceptionType.NotLogin, error.Type);
        }
        finally { http.HttpContext = null; }
    }

    [Theory]
    [InlineData(AuthorizationException.ExceptionType.AccessTokenExpired)]
    [InlineData(AuthorizationException.ExceptionType.TokenException)]
    public async Task ExecuteAsync_WhenAuthenticationFailed_ShouldPreserveTokenError(AuthorizationException.ExceptionType failure)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var http = scope.Resolve<IHttpContextAccessor>();
        http.HttpContext = new DefaultHttpContext();
        http.HttpContext.Features.Set(new AuthorizationException(failure));
        try
        {
            var pipeline = scope.Resolve<IExecutionPipeline>();
            var error = await Assert.ThrowsAsync<AuthorizationException>(() =>
                Run(pipeline, typeof(Protected), nameof(Protected.Restricted), ct));
            Assert.Equal(failure, error.Type);
            Assert.Equal(42, await Run(pipeline, typeof(Protected), nameof(Protected.AnonymousPermission), ct));
        }
        finally { http.HttpContext = null; }
    }

    [Fact]
    public async Task ExecuteAsync_WhenForbiddenCanceledOrMvc_ShouldRespectEachBoundary()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var pipeline = scope.Resolve<IExecutionPipeline>();
        using var identity = scope.Resolve<CallerPrincipalScope>().Use(new ClaimsPrincipal(new ClaimsIdentity("test")));
        var error = await Assert.ThrowsAsync<AuthorizationException>(() => Run(pipeline, typeof(Protected), nameof(Protected.Denied), ct));
        Assert.Equal(AuthorizationException.ExceptionType.PermissionDenied, error.Type);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(pipeline, typeof(Protected), nameof(Protected.Standard), new CancellationToken(true)));
        Assert.Equal(42, await Run(pipeline, typeof(Protected), nameof(Protected.Denied), ct, mvc: true));
    }

    private static Task<int> Run(IExecutionPipeline pipeline, Type type, string? method, CancellationToken ct, bool mvc = false)
    {
        var descriptor = ExecutionDescriptor.ForMethod<string, int>(
            mvc ? MvcExecutionPoints.Action : new ExecutionPoint("test.authorization"), type,
            method is null ? null : type.GetMethod(method), false, ExecutionTransactionMode.Automatic);
        return pipeline.ExecuteAsync(descriptor, "request", new Protected(), () => Task.FromResult(42), ct);
    }

    private sealed class Factory : MonicaTestApplicationFactory<ExecutionAuthorizationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => TestTypeDiscovery.InNamespace("Test.Monica.Authority");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(options =>
            {
                options.AddPermissions("Sample", PermissionScope.Application, p =>
                {
                    p.Read("Open");
                    p.Read("Restricted");
                    p.Read("ReadOnly");
                    p.Read("Unconfigured");
                });
                options.For("Open").AllowAnonymous();
                options.For("ReadOnly").Deny("DemoReadOnly");
                options.For("Restricted").RequireAuthenticated();
            });
            builder.AddAuthorization().ConfigureServices(context => context.Services.AddAuthorization(options =>
                options.AddPolicy("target", policy => policy.RequireAuthenticatedUser().RequireAssertion(c => c.Resource is Protected))));
        }
    }

    [Authorize]
    private sealed class ProtectedClass;

    private sealed class Protected
    {
        [Authorize, AllowAnonymous] public void Open() { }
        [RequirePermission("Open")] public void AnonymousPermission() { }
        [RequirePermission("Restricted")] public void Restricted() { }
        [RequirePermission("ReadOnly")] public void ReadOnly() { }
        [RequirePermission("Unconfigured")] public void Unconfigured() { }
        [Authorize] public void Standard() { }
        [Authorize(Policy = "target")] public void WithTarget() { }
        [Authorize(Roles = "admin")] public void Denied() { }
        public void Unprotected() { }
    }
}
