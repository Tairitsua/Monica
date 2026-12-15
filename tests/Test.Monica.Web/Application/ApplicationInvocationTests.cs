using Monica.Core.Mediator;
using Monica.Application.Invocation.Abstractions;
using Monica.Core.Identity;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Authority.Identity.Services;
using Monica.Core.Results;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Contracts;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;
using Xunit;

namespace Test.Monica.Application;

public sealed class ApplicationInvocationTests
{
    [Fact]
    public async Task Start_WhenHandlerAttributeRequiresAResource_ShouldRejectBeforeDispatch()
    {
        var factory = new InvocationTestApplicationFactory { RequireIdentityResource = true };
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("Testing.Identity", failure.Message);
        Assert.Contains(nameof(QueryHandlerIdentity), failure.Message);
    }

    [Fact]
    public async Task Identity_WhenPermissionAllowsAnonymous_ShouldAgreeAcrossGeneratedHttpLocalAndMediator()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new InvocationTestApplicationFactory { AllowAnonymousIdentity = true }.CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var request = new QueryIdentity();
        Assert.Equal(ResultStatus.Ok, (await scope.Resolve<IMediator>().Send(request, ct)).Status);
        Assert.Equal(ResultStatus.Ok, (await scope.Resolve<ILocalApiInvoker>().InvokeAsync(request, ct)).Status);
        using var http = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await http.PostAsJsonAsync("/test/Testing/queries/Identity", request, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Send_WhenHandlerFails_ShouldRollBackAndAllowNextOperation()
    {
        await using var app = await new InvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var identity = app.Services.GetRequiredService<CallerPrincipalScope>()
            .Use(InvocationTestApplicationFactory.Principal("test"));
        await using var caller = app.CreateScope(TestContext.Current.CancellationToken);
        var client = caller.Resolve<ITestingCommandApi>();
        var failed = await client.Store(new CommandStore("rollback", Fail: true), TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.InternalError, failed.Status);
        Assert.DoesNotContain("private database failure", failed.Message ?? string.Empty);
        Assert.False(((IDictionary<string, object?>?)failed.Metadata)?.ContainsKey("diagnostics") == true);
        Assert.Equal(ResultStatus.Ok, (await client.Store(new CommandStore("committed"), TestContext.Current.CancellationToken)).Status);
        await app.VerifyAsync<OperationDbContext>(async (db, ct) =>
            Assert.Equal(new[] { "committed" }, await db.Entries.Select(entry => entry.Name).ToArrayAsync(ct)), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Http_WhenSharedOperationIsPublished_ShouldBindAndUseHttpCallerThroughNestedLocalApi()
    {
        await using var app = await new InvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var http = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-User", "http-caller");
        using var response = await http.PostAsJsonAsync("/test/Testing/commands/Store", new CommandStore("http-owned"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var receipt = await response.Content.ReadFromJsonAsync<Result<OperationReceipt>>(TestContext.Current.CancellationToken);
        Assert.Equal("http-caller", receipt!.Data!.User);
        Assert.Equal(receipt.Data.ScopeId, receipt.Data.NestedScopeId);
        using var query = await http.PostAsJsonAsync("/test/Testing/queries/Identity", new QueryIdentity(), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var identity = await query.Content.ReadFromJsonAsync<Result<OperationReceipt>>(TestContext.Current.CancellationToken);
        Assert.Equal("http-caller", identity!.Data!.User);
        Assert.NotEqual(receipt.Data.ScopeId, identity.Data.ScopeId);
    }

    [Fact]
    public async Task Send_WhenCanceled_ShouldPropagateCancellationWithoutStartingWork()
    {
        await using var app = await new InvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var identity = app.Services.GetRequiredService<CallerPrincipalScope>()
            .Use(InvocationTestApplicationFactory.Principal("test"));
        await using var caller = app.CreateScope(TestContext.Current.CancellationToken);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.Resolve<ITestingCommandApi>()
            .Store(new CommandStore("canceled"), canceled.Token));
        Assert.Empty(app.Services.GetRequiredService<ScopeLedger>().Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Store_WhenNestedCommandWrites_ShouldShareTransactionAndRollbackTogether(bool fail)
    {
        await using var app = await new InvocationTestApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var identity = app.Services.GetRequiredService<CallerPrincipalScope>()
            .Use(InvocationTestApplicationFactory.Principal("test"));
        await using var caller = app.CreateScope(TestContext.Current.CancellationToken);
        var result = await caller.Resolve<ITestingCommandApi>().Store(new CommandStore("outer", fail) { CallNested = true }, TestContext.Current.CancellationToken);
        Assert.Equal(fail ? ResultStatus.InternalError : ResultStatus.Ok, result.Status);
        if (!fail) Assert.Equal(result.Data!.ScopeId, result.Data.NestedScopeId);
        await app.VerifyAsync<OperationDbContext>(async (db, ct) => Assert.Equal(fail ? 0 : 2, await db.Entries.CountAsync(ct)), TestContext.Current.CancellationToken);
    }
}
