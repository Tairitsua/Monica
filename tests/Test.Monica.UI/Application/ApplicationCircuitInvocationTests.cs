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
using Test.Monica.Application.PublishedLanguages.DomainTesting.Contracts;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;
using Monica.Testing.Persistence;
using Xunit;

namespace Test.Monica.Application.UI;

public sealed class ApplicationCircuitInvocationTests
{
    [Fact]
    public async Task Send_WhenCircuitWritesTwice_ShouldUseFreshScopesAndRetainNestedScope()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var circuit = app.CreateScope(TestContext.Current.CancellationToken);
        circuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("first");
        var client = circuit.Resolve<ITestingCommandApi>();
        var first = await client.Store(new CommandStore("one"), TestContext.Current.CancellationToken);
        circuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("second");
        var second = await client.Store(new CommandStore("two"), TestContext.Current.CancellationToken);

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
        Assert.Null(app.Services.GetRequiredService<CurrentPrincipalContext>().Principal);
    }

    [Fact]
    public async Task Send_WhenConcurrent_ShouldIsolateScopesAndCallerContexts()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var firstCircuit = app.CreateScope(TestContext.Current.CancellationToken);
        await using var secondCircuit = app.CreateScope(TestContext.Current.CancellationToken);
        firstCircuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("alice");
        secondCircuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("bob");
        var calls = await Task.WhenAll(
            firstCircuit.Resolve<ITestingQueryApi>().Identity(new QueryIdentity(true), TestContext.Current.CancellationToken),
            secondCircuit.Resolve<ITestingQueryApi>().Identity(new QueryIdentity(true), TestContext.Current.CancellationToken));
        Assert.All(calls, result => Assert.Equal(ResultStatus.Ok, result.Status));
        Assert.NotEqual(calls[0].Data!.ScopeId, calls[1].Data!.ScopeId);
        Assert.Equal("alice", calls[0].Data!.User);
        Assert.Equal("bob", calls[1].Data!.User);
    }

    [Fact]
    public async Task Send_WhenAnonymousOrDenied_ShouldNotUseAmbientSystemIdentity()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var ambient = app.Services.GetRequiredService<CurrentPrincipalContext>().Use(InvocationTestApplicationFactory.Principal("system"));
        await using var circuit = app.CreateScope(TestContext.Current.CancellationToken);
        circuit.Resolve<CircuitAuthentication>().User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.Equal(ResultStatus.Unauthorized, (await circuit.Resolve<ITestingQueryApi>().Identity(new QueryIdentity(), TestContext.Current.CancellationToken)).Status);
        circuit.Resolve<CircuitAuthentication>().User = InvocationTestApplicationFactory.Principal("denied", allowed: false);
        Assert.Equal(ResultStatus.Forbidden, (await circuit.Resolve<ITestingQueryApi>().Identity(new QueryIdentity(), TestContext.Current.CancellationToken)).Status);
        Assert.Equal("system", app.Services.GetRequiredService<CurrentPrincipalContext>().Principal!.Identity!.Name);
    }

    [Fact]
    public async Task Send_WhenInvalidOrUnauthorized_ShouldMatchHttpAndNotPersist()
    {
        await using var app = await new CircuitInvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var circuit = app.CreateScope(TestContext.Current.CancellationToken);
        var local = await circuit.Resolve<ITestingCommandApi>().Store(new CommandStore(""), TestContext.Current.CancellationToken);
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
        builder.AddApplicationUI();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<CircuitAuthentication>();
        services.AddScoped<IApplicationCallerContext, TestCallerContext>();
        services.AddScoped<AuthenticationStateProvider>(provider => provider.GetRequiredService<CircuitAuthentication>());
    }
}

internal sealed class CircuitAuthentication : AuthenticationStateProvider
{
    public ClaimsPrincipal User { get; set; } = InvocationTestApplicationFactory.Principal("test");
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User));
}

internal sealed class TestCallerContext(CircuitAuthentication authentication) : IApplicationCallerContext
{
    public async ValueTask<ClaimsPrincipal> GetPrincipalAsync(CancellationToken cancellationToken) =>
        (await authentication.GetAuthenticationStateAsync().WaitAsync(cancellationToken)).User;
}
