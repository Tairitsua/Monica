using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Repository.Bulk.Abstractions;
using Monica.Repository.Outbox.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Doubles;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Contracts;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;
using Xunit;

namespace Test.Monica.Application;

public sealed class QueryTransactionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_WhenStandaloneOrIndependent_ShouldNotOpenTransaction(bool independent)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var api = scope.Resolve<IContractReadTransaction>();
        if (independent) api = api.WithTransaction(ApiTransaction.Independent);
        var result = await api.ReadTransaction(new(), token);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.False(result.Data!.HasTransaction);
    }

    [Fact]
    public async Task SharedQuery_WhenParentFlushedUncommittedWrites_ShouldReadSameTransaction()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var manager = scope.Resolve<IUnitOfWorkManager>();
        await manager.RunAsync(async () =>
        {
            scope.Resolve<TransactionPrimaryContext>().Entries.Add(new OperationEntry { Name = "uncommitted" });
            await manager.Current!.FlushAsync(token);
            var result = await scope.Resolve<IContractReadTransaction>().ReadTransaction(new(), token);
            Assert.True(result.Data!.HasTransaction);
            Assert.Equal(1, result.Data.Rows);
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token);
    }

    [Theory]
    [InlineData(ResultStatus.BadRequest)]
    [InlineData(ResultStatus.Unauthorized)]
    [InlineData(ResultStatus.Forbidden)]
    [InlineData(ResultStatus.NotFound)]
    [InlineData(ResultStatus.Conflict)]
    [InlineData(ResultStatus.PayloadTooLarge)]
    [InlineData(ResultStatus.UnsupportedMediaType)]
    public async Task SharedQuery_WhenBusinessRejectionIsHandled_ShouldCommitParentAndOutbox(ResultStatus rejection)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        await scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            var result = await scope.Resolve<IContractReadTransaction>().ReadTransaction(new(rejection), token);
            Assert.Equal(rejection, result.Status);
            scope.Resolve<TransactionPrimaryContext>().Entries.Add(new OperationEntry { Name = "handled query rejection" });
            await scope.Resolve<IDistributedEventBus>().PublishAsync(new TransactionCompleted(), cancellationToken: token);
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
        {
            Assert.Single(await db.Entries.ToListAsync(ct));
            Assert.Single(await db.Set<OutboxMessage>().ToListAsync(ct));
        }, token);
    }

    [Theory]
    [InlineData(ResultStatus.TooManyRequests)]
    [InlineData(ResultStatus.InternalError)]
    [InlineData(ResultStatus.BadGateway)]
    [InlineData(ResultStatus.ServiceUnavailable)]
    [InlineData(ResultStatus.GatewayTimeout)]
    [InlineData(ResultStatus.Unknown)]
    public async Task SharedQuery_WhenFailureResultIsHandled_ShouldCommitParent(ResultStatus rejection)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var manager = scope.Resolve<IUnitOfWorkManager>();
        await manager.RunAsync(async () =>
        {
            scope.Resolve<TransactionPrimaryContext>().Entries.Add(new OperationEntry { Name = "must roll back" });
            await manager.Current!.FlushAsync(token);
            var result = await scope.Resolve<IContractReadTransaction>().ReadTransaction(new(rejection), token);
            Assert.Equal(rejection, result.Status);
            Assert.Null(manager.Current!.FirstFailure);
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(QueryFault.Exception)]
    [InlineData(QueryFault.Cancellation)]
    [InlineData(QueryFault.CaughtSql)]
    public async Task SharedQuery_WhenFaultIsCaught_ShouldCommitParent(QueryFault fault)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var manager = scope.Resolve<IUnitOfWorkManager>();
        await manager.RunAsync(async () =>
        {
            scope.Resolve<TransactionPrimaryContext>().Entries.Add(new OperationEntry { Name = "must roll back" });
            await manager.Current!.FlushAsync(token);
            var invoke = () => scope.Resolve<IContractReadTransaction>().ReadTransaction(new(Fault: fault), token);
            if (fault == QueryFault.CaughtSql)
                Assert.Equal(ResultStatus.BadRequest, (await invoke()).Status);
            else if (fault == QueryFault.Cancellation)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(invoke);
            else
                await Assert.ThrowsAsync<InvalidOperationException>(invoke);
            Assert.Null(manager.Current!.FirstFailure);
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Fact]
    public async Task Query_WhenConsistencyTransactionIsExplicit_ShouldNotFlushUnrelatedTrackedChanges()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new ConsistencyQueryFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var result = await scope.Resolve<IContractConsistentRead>().ConsistentRead(new QueryConsistentRead(), token);
        Assert.True(result.Data!.HasTransaction);
        Assert.Equal(0, result.Data.Rows);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Empty(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(ConsistencyAction.Save)]
    [InlineData(ConsistencyAction.SaveAsync)]
    [InlineData(ConsistencyAction.Flush)]
    [InlineData(ConsistencyAction.DomainEvent)]
    [InlineData(ConsistencyAction.Publish)]
    [InlineData(ConsistencyAction.BulkPublish)]
    [InlineData(ConsistencyAction.LocalPublish)]
    [InlineData(ConsistencyAction.NativeWrite)]
    [InlineData(ConsistencyAction.BulkInsert)]
    [InlineData(ConsistencyAction.SharedCommand)]
    public async Task Query_WhenConsistencyRootAttemptsManagedWrite_ShouldRejectBeforeEffects(ConsistencyAction action)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        // A nontransactional caller preserves the actual exception rather than projecting a presentation result.
        using var caller = scope.Resolve<ExecutionScopeContext>().Enter(scope.ServiceProvider);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IContractConsistentRead>()
            .ConsistentRead(new QueryConsistentRead(action), token));
        Assert.Contains("read-only root", rejected.Message);
        Assert.Equal(0, app.Services.GetRequiredService<TransactionLedger>().ChildCalls);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
        {
            Assert.Empty(await db.Entries.ToListAsync(ct));
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct));
        }, token);
    }

    [Fact]
    public async Task Query_WhenConsistencyRootCallsIndependentCommand_ShouldCommitChild()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory(sharedConnection: false).CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var result = await scope.Resolve<IContractConsistentRead>().ConsistentRead(new(ConsistencyAction.IndependentCommand), token);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.True(result.Data!.HasTransaction);
        Assert.Equal(0, result.Data.Rows);
        Assert.Equal(1, app.Services.GetRequiredService<TransactionLedger>().ChildCalls);
        await app.VerifyAsync<TransactionSecondaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Fact]
    public async Task Query_WhenConsistencyRootPublishesOrdinaryEvents_ShouldPreserveImmediatePublication()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var result = await scope.Resolve<IContractConsistentRead>().ConsistentRead(new(ConsistencyAction.OrdinaryEvents), token);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.True(result.Data!.HasTransaction);
        Assert.Equal(2, app.Services.GetRequiredService<RecordingEventBus>().Recorded<OrdinaryQueryNotice>().Count);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), token);
    }

    [Fact]
    public async Task Command_WhenFeatureDeclaresReadOnly_ShouldRejectBeforeHandler()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var handler = new object();
        var descriptor = ExecutionDescriptor.ForOperation<CommandTransactionChild, Result<TransactionReceipt>>(
            "Ordering.IContractTransactionChild.TransactionChild", typeof(OperationTransactionChild),
            typeof(OperationTransactionChild).GetMethod(nameof(OperationTransactionChild.TransactionChild))!,
            typeof(IContractTransactionChild).GetMethod(nameof(IContractTransactionChild.TransactionChild)), OperationIntent.Command);
        var features = new ExecutionFeatureCollection();
        features.Set(new UnitOfWorkScopeOptions(IsReadOnly: true));
        var request = new CommandTransactionChild();
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IExecutionPipeline>()
            .ExecuteAsync(descriptor, request, handler, () => Task.FromResult(Result.Success(new TransactionReceipt(default, default, default, null))), token, features));
        Assert.Contains("Command cannot declare read-only", rejected.Message);
        Assert.Equal(0, app.Services.GetRequiredService<TransactionLedger>().ChildCalls);
    }
}
