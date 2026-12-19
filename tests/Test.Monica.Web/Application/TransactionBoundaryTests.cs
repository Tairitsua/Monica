using Monica.Core.Identity;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Services;
using Monica.Core.Execution;
using Monica.Core.ExceptionHandling.Exceptions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.ApplicationModel.Models;
using Monica.Modules;
using Monica.Repository.Inbox.Annotations;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Persistence.Services;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Test.Monica.Application.Domains.Testing.Contracts;
using Test.Monica.Application.Domains.Testing.Requests;
using Xunit;

namespace Test.Monica.Application;

public sealed class TransactionBoundaryTests
{
    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 2)]
    public async Task Shared_WhenNestedContextsUseOneConnection_ShouldCommitOrRollbackTogether(bool failParent, bool failChild, int rows)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var result = await caller.Resolve<IOrderingCommandApi>().CoordinateAsync(new(FailParent: failParent, FailChild: failChild), token);
        Assert.Equal(rows == 0 ? ResultStatus.InternalError : ResultStatus.Ok, result.Status);
        if (rows > 0 && !failChild)
        {
            Assert.Equal(result.Data!.ScopeId, result.Data.ChildScopeId);
            Assert.Equal(result.Data.ScopeId, result.Data.GrandchildScopeId);
        }
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Equal(rows, await db.Entries.CountAsync(ct)), token);
    }

    [Theory]
    [InlineData(true, ResultStatus.Conflict)]
    [InlineData(false, ResultStatus.InternalError)]
    public async Task Shared_WhenOwnerFailsAfterFlush_ShouldRollbackWritesAndOnlyExposeBusinessReasons(
        bool businessRejection, ResultStatus expected)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var reason = $"Order {Guid.NewGuid():N} rejected.";
        const string diagnostic = "private inventory details";
        caller.Resolve<TransactionLedger>().FailureAfterFlush = businessRejection
            ? new BusinessException(reason, ResultStatus.Conflict, diagnostic)
            : new InvalidOperationException(diagnostic);

        var result = await caller.Resolve<IOrderingCommandApi>().CoordinateAsync(new(), token);

        Assert.Equal(expected, result.Status);
        if (businessRejection) Assert.Equal(reason, result.Message);
        Assert.DoesNotContain(diagnostic, System.Text.Json.JsonSerializer.Serialize(result));
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
        {
            Assert.Empty(await db.Entries.ToListAsync(ct));
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct));
        }, token);
        Assert.Equal(0, await app.DrainOutboxAsync<TransactionPrimaryContext>(cancellationToken: token));
    }

    [Fact]
    public async Task Shared_WhenNestedConnectionIsIndependent_ShouldRejectBeforeChildAndRollbackParent()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory(sharedConnection: false).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var result = await caller.Resolve<IOrderingCommandApi>().CoordinateAsync(new(), token);
        Assert.Equal(ResultStatus.InternalError, result.Status);
        Assert.Equal(0, app.Services.GetRequiredService<TransactionLedger>().ChildCalls);
        await AssertRowsAsync(app, 0, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Independent_WhenParentFails_ShouldPreserveChildCommitAndRestoreParent(bool callOriginalAfterView)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory(sharedConnection: false).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        using var identity = app.Services.GetRequiredService<CallerPrincipalScope>().Use(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "original-caller")], "test")));
        var result = await caller.Resolve<IOrderingCommandApi>()
            .CoordinateAsync(new(Independent: true, FailParent: true, CallOriginalAfterView: callOriginalAfterView), token);
        Assert.Equal(ResultStatus.InternalError, result.Status);
        var ledger = app.Services.GetRequiredService<TransactionLedger>();
        Assert.Equal(1, ledger.ChildCalls);
        Assert.NotEqual(ledger.ParentScope, ledger.ChildScope);
        Assert.Equal(ledger.ChildScope, ledger.GrandchildScope);
        Assert.Equal("original-caller", ledger.ChildUser);
        Assert.True(ledger.ParentRestored);
        Assert.Equal(callOriginalAfterView, ledger.OriginalRejected);
        Assert.Null(app.Services.GetRequiredService<ExecutionScopeContext>().Services);
        await AssertRowsAsync(app, 0, 1);
    }

    [Fact]
    public async Task Independent_WhenChildReturnsFailure_ShouldCommitChildAndParent()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory(sharedConnection: false).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var result = await caller.Resolve<IOrderingCommandApi>().CoordinateAsync(new(Independent: true, FailChild: true), token);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.True(app.Services.GetRequiredService<TransactionLedger>().ParentRestored);
        await AssertRowsAsync(app, 1, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receive_WhenHandlerCallsGeneratedApi_ShouldKeepInboxBusinessAndOutboxAtomic(bool failFirst)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        await caller.Resolve<IDistributedEventBus>().SubscribeAsync<ForeignTransactionNotice, TransactionNoticeHandler>();
        var message = caller.Resolve<IEventMessageFactory>().Prepare(typeof(ForeignTransactionNotice), new ForeignTransactionNotice(),
            EventSubscriptionScope.Distributed);
        var ledger = app.Services.GetRequiredService<TransactionLedger>();
        ledger.FailEvent = failFirst;
        if (failFirst)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => caller.Resolve<IEventReceiveDispatcher>().DispatchAsync(message, token));
            await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
            {
                Assert.Empty(await db.Entries.ToListAsync(ct));
                Assert.Empty(await db.Set<InboxReceipt>().ToListAsync(ct));
                Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct));
            }, token);
        }
        ledger.FailEvent = false;
        await caller.Resolve<IEventReceiveDispatcher>().DispatchAsync(message, token);
        await caller.Resolve<IEventReceiveDispatcher>().DispatchAsync(message, token);
        Assert.Equal(failFirst ? 2 : 1, ledger.ChildCalls);
        Assert.Equal(ledger.EventScope, ledger.ChildScope);
        Assert.Equal(ledger.ChildScope, ledger.GrandchildScope);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
        {
            Assert.Single(await db.Entries.ToListAsync(ct));
            Assert.Single(await db.Set<InboxReceipt>().ToListAsync(ct));
            Assert.Single(await db.Set<OutboxMessage>().ToListAsync(ct));
        }, token);
        Assert.Equal(1, await app.DrainOutboxAsync<TransactionPrimaryContext>(cancellationToken: token));
        Assert.Equal(0, await app.DrainOutboxAsync<TransactionPrimaryContext>(cancellationToken: token));
    }

    private static async Task AssertRowsAsync(MonicaTestApplication app, int primary, int secondary)
    {
        var token = TestContext.Current.CancellationToken;
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Equal(primary, await db.Entries.CountAsync(ct)), token);
        await app.VerifyAsync<TransactionSecondaryContext>(async (db, ct) => Assert.Equal(secondary, await db.Entries.CountAsync(ct)), token);
    }

    [Fact]
    public async Task Independent_WhenChildCancels_ShouldRestoreParentScopeAndLeaveItsTransactionUsable()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        app.Services.GetRequiredService<TransactionLedger>().ChildCancellation = cancellation;
        var queries = caller.Resolve<IOrderingQueryApi>();
        await caller.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queries.WithTransaction(ApiTransaction.Independent)
                .TransactionScopeAsync(new(Cancel: true), cancellation.Token));
            var restored = await queries.TransactionScopeAsync(new(), token);
            Assert.Equal(caller.Resolve<TransactionScope>().Id, restored.Data);
            caller.Resolve<TransactionPrimaryContext>().Entries.Add(new OperationEntry { Name = "parent survived" });
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token);
        Assert.Null(app.Services.GetRequiredService<ExecutionScopeContext>().Services);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }
}
