using Monica.Core.Execution;
using Monica.Repository.UnitOfWork.Abstractions;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Test.Monica.Repository.Hosting;
using Test.Monica.Repository.Persistence;
using Xunit;

namespace Test.Monica.Repository.UnitOfWork;

public sealed class UnitOfWorkManagerTests
{
    [Fact]
    public async Task RunAsync_WhenCancellationAndRollbackFail_ShouldPreservePrimaryException()
    {
        using var cancellation = new CancellationTokenSource();
        var rollbackFailure = new InvalidOperationException("rollback failed");
        var interceptor = new RollbackFailure(rollbackFailure);
        await using var app = await new RepositoryScenarioFactory(interceptor: interceptor)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var operationFailure = new OperationCanceledException(cancellation.Token);
        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => app.ExecuteAsync(async scope =>
        {
            scope.Resolve<TestRepositoryDbContext>().Add(new SoftDeleteAuditRow { Title = "rolled back on dispose" });
            await scope.Resolve<TestRepositoryDbContext>().SaveChangesAsync(cancellation.Token);
            await cancellation.CancelAsync();
            await ThrowOperationAsync(operationFailure);
        }, cancellationToken: cancellation.Token));
        Assert.Same(operationFailure, thrown);
        Assert.Contains(nameof(ThrowOperationAsync), thrown.StackTrace);
        Assert.Same(rollbackFailure, thrown.Data["Monica.Repository.UnitOfWork.RollbackException"]);
        Assert.False(interceptor.RollbackToken.CanBeCanceled);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(0, await db.SoftDeleteRows.CountAsync(ct)), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NestedExecution_CannotReplaceTheOwnerThroughAnotherPipelineOrManager()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: token);
        await app.ExecuteAsync(async owner =>
        {
            var manager = owner.Resolve<IUnitOfWorkManager>();
            var id = manager.Current!.Id;
            await using var child = app.CreateScope(token);
            var direct = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                child.Resolve<IUnitOfWorkManager>().RunAsync(() => Task.CompletedTask, cancellationToken: token));
            var pipeline = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                app.ExecuteAsync(_ => Task.CompletedTask, cancellationToken: token));
            Assert.Contains("ApiTransaction.Independent", direct.Message, StringComparison.Ordinal);
            Assert.Contains("ApiTransaction.Independent", pipeline.Message, StringComparison.Ordinal);
            Assert.Equal(id, manager.Current!.Id);
        }, cancellationToken: token);
    }

    [Fact]
    public async Task OnCommitted_WaitsForOwnerAndRunsInOrderOutsideTheTransaction()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: token);
        var events = new List<int>();
        await app.ExecuteAsync(async scope =>
        {
            var owner = scope.Resolve<IUnitOfWorkManager>();
            var execution = scope.Resolve<ExecutionScopeContext>();
            owner.Current!.OnCommitted(async () =>
            {
                Assert.Null(execution.Services);
                Assert.Null(owner.Current);
                await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
                    Assert.Equal(1, await db.SoftDeleteRows.CountAsync(ct)), token);
                events.Add(1);
            });
            await owner.RunAsync(() =>
            {
                owner.Current!.OnCommitted(() => { events.Add(2); return Task.CompletedTask; });
                scope.Resolve<TestRepositoryDbContext>().Add(new SoftDeleteAuditRow { Title = "committed" });
                return Task.CompletedTask;
            }, cancellationToken: token);
            Assert.Empty(events);
        }, cancellationToken: token);
        Assert.Equal([1, 2], events);
    }

    [Fact]
    public async Task OnCommitted_RollbackDiscardsActionsAndCallbackFailureCannotRollBack()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: token);
        var callbacks = 0;
        var error = new InvalidOperationException("failed");
        foreach (var failBeforeCommit in new[] { true, false })
        {
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(scope =>
            {
                scope.Resolve<TestRepositoryDbContext>().Add(new SoftDeleteAuditRow { Title = "write" });
                var current = scope.Resolve<IUnitOfWorkManager>().Current!;
                current.OnCommitted(() => { callbacks++; return Task.FromException(error); });
                current.OnCommitted(() => { callbacks++; return Task.CompletedTask; });
                return failBeforeCommit ? Task.FromException(error) : Task.CompletedTask;
            }, cancellationToken: token));
            Assert.Same(error, thrown);
            Assert.Equal(failBeforeCommit ? 0 : 1, callbacks);
        }
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(1, await db.SoftDeleteRows.CountAsync(ct)), token);
    }

    [Fact]
    public async Task OnCommitted_FailedCommitDiscardsAllActions()
    {
        var token = TestContext.Current.CancellationToken;
        var interceptor = new CommitFailure();
        await using var app = await new RepositoryScenarioFactory(interceptor: interceptor)
            .CreateAsync(cancellationToken: token);
        var called = false;
        interceptor.Armed = true;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => app.ExecuteAsync(scope =>
        {
            scope.Resolve<IUnitOfWorkManager>().Current!.OnCommitted(() => { called = true; return Task.CompletedTask; });
            scope.Resolve<TestRepositoryDbContext>().Add(new SoftDeleteAuditRow { Title = "rejected" });
            return Task.CompletedTask;
        }, cancellationToken: token));
        Assert.False(called);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(0, await db.SoftDeleteRows.CountAsync(ct)), token);
    }

    private sealed class CommitFailure : DbTransactionInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Armed) return ValueTask.FromResult(result);
            Armed = false;
            throw new DbUpdateConcurrencyException("commit failed");
        }
    }

    private static async Task ThrowOperationAsync(Exception failure)
    {
        await Task.Yield();
        throw failure;
    }

    private sealed class RollbackFailure(Exception failure) : DbTransactionInterceptor
    {
        public CancellationToken RollbackToken { get; private set; }
        public override ValueTask<InterceptionResult> TransactionRollingBackAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            RollbackToken = cancellationToken;
            throw failure;
        }
    }
}
