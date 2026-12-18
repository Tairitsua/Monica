using Microsoft.AspNetCore.Http;
using Monica.UI.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Monica.Core.Identity;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.Authority.Identity.Services;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Test.Monica.Application.Domains.Testing.Contracts;
using Test.Monica.Application.Domains.Testing.Requests;
using Monica.Testing.Persistence;
using Xunit;

namespace Test.Monica.Application.UI;

public sealed class ApplicationCircuitInvocationTests
{
    [Fact]
    public async Task PermissionViewState_ShouldDeferOnlyDecisionsThatCanChangeWithTheResource()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var view = scope.Resolve<PermissionViewState>();
        var batch = await view.EvaluateBatchAsync(["Item.Change", "Item.Delete", "Item.Transfer"], ct);
        Assert.Equal(PermissionAvailability.RequiresResource, batch["Item.Change"].Availability);
        Assert.Null(batch["Item.Change"].Decision);
        Assert.True((await view.EvaluateAsync("Item.Change", "mine", ct)).IsAllowed);
        foreach (var (name, code) in new[] { ("Item.Delete", "ReadOnly"), ("Item.Transfer", "Unconfigured") })
        {
            var single = await view.EvaluateAsync(name, ct: ct);
            Assert.Equal(PermissionAvailability.Denied, single.Availability);
            Assert.Equal(code, single.Decision?.ReasonCode);
            Assert.Equal(single, batch[name]);
        }
    }

    [Fact]
    public async Task EvaluateBatch_WhenCircuitIdentityChanges_ShouldReadLiveCallerAndHonorExplicitAnonymousScope()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var http = scope.Resolve<IHttpContextAccessor>();
        var circuit = (CircuitHandler)scope.Resolve<ICircuitPrincipalAccessor>();
        var identity = scope.Resolve<CircuitAuthentication>();
        var caller = scope.Resolve<ICallerPrincipalResolver>();
        var view = scope.Resolve<PermissionViewState>();
        identity.User = InvocationTestApplicationFactory.Principal("circuit");
        http.HttpContext = new DefaultHttpContext { User = InvocationTestApplicationFactory.Principal("http") };
        try
        {
            Assert.Equal("http", (await caller.GetPrincipalAsync(ct)).Identity!.Name);
            await circuit.OnCircuitOpenedAsync(null!, ct);
            Assert.Equal("circuit", caller.Principal.Identity!.Name);
            var entries = await view.EvaluateBatchAsync(["Testing.Identity", "testing.identity"], ct);
            Assert.True(Assert.Single(entries).Value.IsAllowed);
            using (scope.Resolve<CallerPrincipalScope>().Use(new ClaimsPrincipal()))
            {
                var anonymous = await view.EvaluateAsync("Testing.Identity", ct: ct);
                Assert.Equal(PermissionFailureKind.Unauthenticated, anonymous.Decision?.FailureKind);
            }
            identity.User = InvocationTestApplicationFactory.Principal("denied", allowed: false);
            var updated = await view.EvaluateBatchAsync(["Testing.Identity"], ct);
            Assert.Equal(PermissionFailureKind.Forbidden, updated["Testing.Identity"].Decision?.FailureKind);
            await circuit.OnCircuitClosedAsync(null!, ct);
            Assert.Equal("http", caller.Principal.Identity!.Name);
        }
        finally { http.HttpContext = null; }
    }

    [Fact]
    public async Task Send_WhenCircuitWritesTwice_ShouldUseFreshScopesAndRetainNestedScope()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var circuit = app.CreateScope(TestContext.Current.CancellationToken);
        await ((CircuitHandler)circuit.Resolve<ICircuitPrincipalAccessor>()).OnCircuitOpenedAsync(null!, TestContext.Current.CancellationToken);
        circuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("first");
        var client = circuit.Resolve<IOrderingCommandApi>();
        var first = await client.StoreAsync(new CommandStore("one"), TestContext.Current.CancellationToken);
        circuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("second");
        var second = await client.StoreAsync(new CommandStore("two"), TestContext.Current.CancellationToken);

        Assert.Equal(ResultStatus.Ok, first.Status);
        Assert.Equal(ResultStatus.Ok, second.Status);
        Assert.NotEqual(first.Data!.ScopeId, second.Data!.ScopeId);
        Assert.Equal(first.Data.ScopeId, first.Data.NestedScopeId);
        Assert.Equal(second.Data.ScopeId, second.Data.NestedScopeId);
        Assert.Equal("first", first.Data.User);
        Assert.Equal("second", second.Data.User);
        Assert.True(app.Services.GetRequiredService<ScopeLedger>().Disposed[first.Data.ScopeId]);
        Assert.True(app.Services.GetRequiredService<ScopeLedger>().Disposed[second.Data.ScopeId]);
        await app.VerifyAsync<OperationDbContext>(async (db, ct) => Assert.Equal(2, await db.Entries.CountAsync(ct)), TestContext.Current.CancellationToken);
        Assert.Null(app.Services.GetRequiredService<CallerPrincipalScope>().Current);
    }

    [Fact]
    public async Task Send_WhenConcurrent_ShouldIsolateScopesAndCallerContexts()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var firstCircuit = app.CreateScope(TestContext.Current.CancellationToken);
        await ((CircuitHandler)firstCircuit.Resolve<ICircuitPrincipalAccessor>()).OnCircuitOpenedAsync(null!, TestContext.Current.CancellationToken);
        await using var secondCircuit = app.CreateScope(TestContext.Current.CancellationToken);
        await ((CircuitHandler)secondCircuit.Resolve<ICircuitPrincipalAccessor>()).OnCircuitOpenedAsync(null!, TestContext.Current.CancellationToken);
        firstCircuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("alice");
        secondCircuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("bob");
        var calls = await Task.WhenAll(
            firstCircuit.Resolve<IOrderingQueryApi>().IdentityAsync(new QueryIdentity(true), TestContext.Current.CancellationToken),
            secondCircuit.Resolve<IOrderingQueryApi>().IdentityAsync(new QueryIdentity(true), TestContext.Current.CancellationToken));
        Assert.All(calls, result => Assert.Equal(ResultStatus.Ok, result.Status));
        Assert.NotEqual(calls[0].Data!.ScopeId, calls[1].Data!.ScopeId);
        Assert.Equal("alice", calls[0].Data!.User);
        Assert.Equal("bob", calls[1].Data!.User);
    }

    [Fact]
    public async Task Send_WhenAnonymousOrDenied_ShouldNotUseAmbientSystemIdentity()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var circuit = app.CreateScope(TestContext.Current.CancellationToken);
        await ((CircuitHandler)circuit.Resolve<ICircuitPrincipalAccessor>()).OnCircuitOpenedAsync(null!, TestContext.Current.CancellationToken);
        circuit.Resolve<CircuitAuthentication>().User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.Equal(ResultStatus.Unauthorized, (await circuit.Resolve<IOrderingQueryApi>().IdentityAsync(new QueryIdentity(), TestContext.Current.CancellationToken)).Status);
        circuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("denied", allowed: false);
        Assert.Equal(ResultStatus.Forbidden, (await circuit.Resolve<IOrderingQueryApi>().IdentityAsync(new QueryIdentity(), TestContext.Current.CancellationToken)).Status);
        using var ambient = app.Services.GetRequiredService<CallerPrincipalScope>().Use(InvocationTestApplicationFactory.Principal("explicit"));
        Assert.Equal("explicit", (await circuit.Resolve<ICallerPrincipalResolver>().GetPrincipalAsync(TestContext.Current.CancellationToken)).Identity!.Name);
    }

    [Fact]
    public async Task Send_WhenInvalidOrUnauthorized_ShouldMatchHttpAndNotPersist()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var circuit = app.CreateScope(TestContext.Current.CancellationToken);
        await ((CircuitHandler)circuit.Resolve<ICircuitPrincipalAccessor>()).OnCircuitOpenedAsync(null!, TestContext.Current.CancellationToken);
        var local = await circuit.Resolve<IOrderingCommandApi>().StoreAsync(new CommandStore(""), TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.BadRequest, local.Status);
        using var http = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-User", "test");
        using var invalid = await http.PostAsJsonAsync("/test/Testing/commands/Store", new CommandStore(""), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        http.DefaultRequestHeaders.Remove("X-Test-User");
        using var denied = await http.PostAsJsonAsync("/test/Testing/commands/Store", new CommandStore("denied"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await app.VerifyAsync<OperationDbContext>(async (db, ct) => Assert.Equal(0, await db.Entries.CountAsync(ct)), TestContext.Current.CancellationToken);
    }
}

internal sealed class CircuitInvocationTestApplicationFactory : InvocationTestApplicationFactory
{
    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        base.ConfigureMonica(builder);
        builder.AddAuthorization(auth =>
        {
            auth.AddPermissions("Item", PermissionScope.Application, permissions =>
            {
                permissions.Write("Item.Change").RequiresResource<string>();
                permissions.Write("Item.Delete").RequiresResource<string>();
                permissions.Write("Item.Transfer").RequiresResource<string>();
            });
            auth.For("Item.Change").AllowAnonymous();
            auth.For("Item.Delete").Deny("ReadOnly");
        });
        builder.AddApplicationUI();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<CircuitAuthentication>();
        services.AddScoped<AuthenticationStateProvider>(provider => provider.GetRequiredService<CircuitAuthentication>());
    }
}

internal sealed class CircuitAuthentication : AuthenticationStateProvider
{
    public ClaimsPrincipal User { get; set; } = InvocationTestApplicationFactory.Principal("test");
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User));
}
