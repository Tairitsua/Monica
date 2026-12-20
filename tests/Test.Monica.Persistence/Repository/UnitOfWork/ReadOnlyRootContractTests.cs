using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.Repository.Bulk.Abstractions;
using Monica.Repository.Outbox.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Test.Monica.Repository.Hosting;
using Test.Monica.Repository.Persistence;
using Xunit;

namespace Test.Monica.Repository.UnitOfWork;

public sealed class ReadOnlyRootContractTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static UnitOfWorkScopeOptions ReadOnlyRoot => new(IsReadOnly: true);

    [Fact]
    public async Task OnCommitted_WhenRootIsReadOnly_ShouldRejectRegistration()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(scope =>
        {
            scope.Resolve<IUnitOfWorkManager>().Current!.OnCommitted(() => Task.CompletedTask);
            return Task.CompletedTask;
        }, ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
    }

    [Fact]
    public async Task Enqueue_WhenRootIsReadOnly_ShouldRejectBeforeHandling()
    {
        var seen = new List<string>();
        await using var app = await new RepositoryScenarioFactory(configure: services =>
        {
            services.AddSingleton(seen);
            services.AddScoped<IDomainEventHandler<Effect>, EffectHandler>();
        }).CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(scope =>
        {
            scope.Resolve<IDomainEventQueue>().Enqueue(new Effect());
            return Task.CompletedTask;
        }, ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        Assert.Empty(seen);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(0, await db.HardDeleteRows.CountAsync(ct)), Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publish_WhenRootIsReadOnly_ShouldRejectBeforeStaging(bool local)
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(scope => local
            ? scope.Resolve<ILocalEventBus>().PublishAsync(new LocalNotice("dropped"), cancellationToken: Token)
            : scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("dropped"), cancellationToken: Token),
            ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Fact]
    public async Task Enqueue_WhenReadOnlyParticipantJoinsWritableRoot_ShouldDrainAtRoot()
    {
        var seen = new List<string>();
        await using var app = await new RepositoryScenarioFactory(configure: services =>
        {
            services.AddSingleton(seen);
            services.AddScoped<IDomainEventHandler<Effect>, EffectHandler>();
        }).CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(scope => scope.Resolve<IUnitOfWorkManager>().RunAsync(() =>
        {
            Assert.False(scope.Resolve<IUnitOfWorkManager>().Current!.IsReadOnly);
            scope.Resolve<IDomainEventQueue>().Enqueue(new Effect());
            return Task.CompletedTask;
        }, ReadOnlyRoot, Token), cancellationToken: Token);
        Assert.Equal(["handled"], seen);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(1, await db.HardDeleteRows.CountAsync(ct)), Token);
    }

    [Fact]
    public async Task Publish_WhenReadOnlyParticipantJoinsWritableRoot_ShouldCommitWithRoot()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(scope => scope.Resolve<IUnitOfWorkManager>().RunAsync(
            () => scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("nested"), cancellationToken: Token),
            ReadOnlyRoot, Token), cancellationToken: Token);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Single(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_WhenWritableParticipantJoinsReadOnlyRoot_ShouldRejectBeforeWork(bool explicitOptions)
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var childCalls = 0;
        await app.ExecuteAsync(async scope =>
        {
            var manager = scope.Resolve<IUnitOfWorkManager>();
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(() =>
            {
                childCalls++;
                return Task.CompletedTask;
            }, explicitOptions ? new UnitOfWorkScopeOptions(IsReadOnly: false) : null, Token));
            Assert.Contains("read-only root", rejected.Message);
            Assert.Null(manager.Current!.FirstFailure);
            Assert.True(manager.Current.IsReadOnly);
        }, ReadOnlyRoot, Token);
        Assert.Equal(0, childCalls);
    }

    [Fact]
    public async Task RunAsync_WhenReadOnlyParticipantJoinsReadOnlyRoot_ShouldInheritCapabilityAndAllowReads()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(async scope =>
        {
            var manager = scope.Resolve<IUnitOfWorkManager>();
            var root = manager.Current!;
            Assert.True(root.IsReadOnly);
            await manager.RunAsync(async () =>
            {
                Assert.Same(root, manager.Current);
                Assert.True(root.IsReadOnly);
                Assert.Equal(0, await scope.Resolve<TestRepositoryDbContext>().HardDeleteRows.CountAsync(Token));
            }, ReadOnlyRoot, Token);
        }, ReadOnlyRoot, Token);
    }

    [Fact]
    public async Task FlushAsync_WhenReadOnlyRootRaisesEntityProjections_ShouldRejectBeforeWriting()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(async scope =>
        {
            scope.Resolve<TestRepositoryDbContext>().SoftDeleteRows.Add(new SoftDeleteAuditRow { Title = "rejected" });
            await scope.Resolve<IUnitOfWorkManager>().Current!.FlushAsync(Token);
        }, ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
        {
            Assert.Empty(await db.SoftDeleteRows.ToListAsync(ct));
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct));
        }, Token);
    }

    [Fact]
    public async Task Write_WhenReadOnlyRootHasAborted_ShouldPreferFirstFailureAcrossWriteGates()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var failure = await Assert.ThrowsAsync<TransactionRollbackOnlyException>(() => app.ExecuteAsync(async scope =>
        {
            var manager = scope.Resolve<IUnitOfWorkManager>();
            var operation = manager.Current!;
            var db = scope.Resolve<TestRepositoryDbContext>();
            var first = Assert.Throws<TransactionRollbackOnlyException>(() => operation.Abort()).FirstFailure;
            Assert.Same(first, Assert.Throws<TransactionRollbackOnlyException>(() => db.SaveChanges()).FirstFailure);
            await RejectAsync(() => db.SaveChangesAsync(Token));
            await RejectAsync(() => operation.FlushAsync(Token));
            Assert.Same(first, Assert.Throws<TransactionRollbackOnlyException>(() => scope.Resolve<IDomainEventQueue>().Enqueue(new Effect())).FirstFailure);
            await RejectAsync(() => scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("rejected"), cancellationToken: Token));
            await RejectAsync(() => scope.Resolve<ITransactionalEventSink>().StageAsync(() => throw new ApplicationException("Preparation must not run."), Token).AsTask());
            await RejectAsync(() => db.ExecuteSnapshotWriteAsync<int>([typeof(HardDeleteRow)], _ => throw new ApplicationException("Write must not run."), Token));
            await RejectAsync(() => scope.Resolve<IBulkWriter>().Insert(db, new[] { new HardDeleteRow() }).ExecuteAsync(Token));
            await RejectAsync(() => manager.RunAsync(() => throw new ApplicationException("Child must not run."), cancellationToken: Token));
            Assert.Same(first, operation.FirstFailure);

            async Task RejectAsync(Func<Task> write)
                => Assert.Same(first, (await Assert.ThrowsAsync<TransactionRollbackOnlyException>(write)).FirstFailure);
        }, ReadOnlyRoot, Token));
        Assert.Equal("Explicit", failure.FirstFailure.Source);
    }

    [Fact]
    public async Task Drain_WhenHandlerSwallowsAbort_ShouldStopBeforeNextHandlerAndEvent()
    {
        var seen = new List<string>();
        await using var app = await new RepositoryScenarioFactory(configure: services =>
        {
            services.AddSingleton(seen);
            services.AddScoped<IDomainEventHandler<Effect>, AbortHandler>();
            services.AddScoped<IDomainEventHandler<Effect>, EffectHandler>();
        }).CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<TransactionRollbackOnlyException>(() => app.ExecuteAsync(scope =>
        {
            var queue = scope.Resolve<IDomainEventQueue>();
            queue.Enqueue(new Effect());
            queue.Enqueue(new Effect());
            return Task.CompletedTask;
        }, cancellationToken: Token));
        Assert.Equal("Explicit", rejected.FirstFailure.Source);
        Assert.Equal(["aborted"], seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageAsync_WhenOutboxOwnerIsSaving_ShouldRejectBeforePreparationAndRetainExistingMessages(bool finalFlush)
    {
        var observer = new SaveCallback();
        var callbacks = 0;
        await using var app = await new RepositoryScenarioFactory(interceptor: observer).CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(async scope =>
        {
            var db = scope.Resolve<TestRepositoryDbContext>();
            var manager = scope.Resolve<IUnitOfWorkManager>();
            var sink = scope.Resolve<ITransactionalEventSink>();
            observer.Saved = async context =>
            {
                // The last EF save already contains the pending Outbox rows. Staging now would lose the new message.
                if (!context.ChangeTracker.Entries<OutboxMessage>().Any()) return;
                callbacks++;
                var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => sink.StageAsync(
                    () => throw new ApplicationException("Preparation must not run."), Token).AsTask());
                Assert.Contains(finalFlush ? "Flushing" : "while the primary transaction context is saving", rejected.Message);
                if (!finalFlush) return;
                Assert.Contains("Flushing", Assert.Throws<InvalidOperationException>(() => scope.Resolve<IDomainEventQueue>().Enqueue(new Effect())).Message);
                Assert.Contains("Flushing", (await Assert.ThrowsAsync<InvalidOperationException>(() => manager.Current!.FlushAsync(Token))).Message);
                Assert.Contains("Flushing", (await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(
                    () => throw new ApplicationException("Nested work must not run."), cancellationToken: Token))).Message);
                Assert.Contains("Flushing", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.ExecuteSnapshotWriteAsync(
                    [typeof(HardDeleteRow)], _ => Task.FromResult(0), Token))).Message);
                Assert.Contains("Flushing", (await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IBulkWriter>()
                    .Insert(db, new[] { new HardDeleteRow() }).ExecuteAsync(Token))).Message);
                db.ValidateDatabaseAccess();
            };
            db.Add(new GeneratedKeyRow { Title = "projected" });
            await scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("staged"), cancellationToken: Token);
            if (!finalFlush)
            {
                await db.SaveChangesAsync(Token);
                observer.Saved = null;
            }
            Assert.Null(manager.Current!.FirstFailure);
        }, cancellationToken: Token);
        Assert.Equal(1, callbacks);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
        {
            Assert.Single(await db.GeneratedRows.ToListAsync(ct));
            Assert.Equal(2, await db.Set<OutboxMessage>().CountAsync(ct));
        }, Token);
    }

    [Fact]
    public async Task StageAsync_WhenPreparationSwallowsAbort_ShouldRejectBeforeStaging()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        ExecutionTransactionFailure? first = null;
        var rejected = await Assert.ThrowsAsync<TransactionRollbackOnlyException>(() => app.ExecuteAsync(async scope =>
        {
            var operation = scope.Resolve<IUnitOfWorkManager>().Current!;
            var message = scope.Resolve<IEventMessageFactory>().Prepare(typeof(IntegrationNotice), new IntegrationNotice("aborted"), EventSubscriptionScope.Distributed);
            var stage = await Assert.ThrowsAsync<TransactionRollbackOnlyException>(() => scope.Resolve<ITransactionalEventSink>().StageAsync(() =>
            {
                first = Assert.Throws<TransactionRollbackOnlyException>(() => operation.Abort()).FirstFailure;
                return [message];
            }, Token).AsTask());
            Assert.Same(first, stage.FirstFailure);
        }, cancellationToken: Token));
        Assert.Same(first, rejected.FirstFailure);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) => Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_WhenStartingOrCommitting_ShouldRejectReentryAndCloseBeforeCommit(bool readOnly)
    {
        var observer = new LifecycleObserver();
        await using var app = await new RepositoryScenarioFactory(interceptor: observer).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var db = scope.Resolve<TestRepositoryDbContext>();
        var manager = scope.Resolve<IUnitOfWorkManager>();
        var boundary = scope.Resolve<IExecutionTransaction>();
        var queue = scope.Resolve<IDomainEventQueue>();
        IUnitOfWork? operation = null;
        var starting = false;
        var committed = false;
        observer.Reset();
        observer.Starting = async () =>
        {
            starting = true;
            Assert.Null(manager.Current);
            Assert.False(boundary.IsOperationActive);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(
                () => throw new ApplicationException("Root work must not reenter."), cancellationToken: Token));
            Assert.Throws<InvalidOperationException>(() => queue.Enqueue(new Effect()));
        };
        observer.Committed = async () =>
        {
            committed = true;
            Assert.Null(manager.Current);
            Assert.False(boundary.IsActive);
            Assert.Contains("scope has ended", Assert.Throws<InvalidOperationException>(() => operation!.Abort()).Message);
            Assert.Contains("scope has ended", Assert.Throws<InvalidOperationException>(() => queue.Enqueue(new Effect())).Message);
            Assert.Throws<InvalidOperationException>(() => scope.Resolve<ExecutionScopeContext>().GetActiveUnitOfWorkServices());
            await Assert.ThrowsAsync<InvalidOperationException>(() => operation!.FlushAsync(Token));
            Assert.Null(boundary.FirstFailure);
        };
        await manager.RunAsync(() =>
        {
            operation = manager.Current!;
            Assert.Equal(readOnly, operation.IsReadOnly);
            Assert.True(boundary.IsOperationActive);
            Assert.True(boundary.IsActive);
            return Task.CompletedTask;
        }, new UnitOfWorkScopeOptions(IsReadOnly: readOnly), Token);
        Assert.True(starting);
        Assert.True(committed);
        Assert.Equal(1, observer.Commits);
        Assert.Equal(0, observer.Rollbacks);
        Assert.Null(operation!.FirstFailure);
        Assert.Throws<InvalidOperationException>(() => queue.Enqueue(new Effect()));
    }

    [Fact]
    public async Task RunAsync_WhenPhysicalCommitFails_ShouldRollBackAndKeepScopeTerminal()
    {
        var observer = new LifecycleObserver();
        await using var app = await new RepositoryScenarioFactory(interceptor: observer).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var manager = scope.Resolve<IUnitOfWorkManager>();
        var original = new ApplicationException("Commit rejected before physical commit.");
        observer.Reset();
        observer.Committing = () => throw original;
        var rejected = await Assert.ThrowsAsync<ApplicationException>(() => manager.RunAsync(() =>
        {
            scope.Resolve<TestRepositoryDbContext>().HardDeleteRows.Add(new HardDeleteRow { Title = "rolled back" });
            return Task.CompletedTask;
        }, cancellationToken: Token));
        Assert.Same(original, rejected);
        Assert.Equal(1, observer.Rollbacks);
        Assert.Null(manager.Current);
        Assert.Same(original, scope.Resolve<IExecutionTransaction>().FirstFailure!.Exception);
        Assert.Contains("scope has ended", Assert.Throws<InvalidOperationException>(() =>
            scope.Resolve<IDomainEventQueue>().Enqueue(new Effect())).Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) => Assert.Empty(await db.HardDeleteRows.ToListAsync(ct)), Token);
    }

    public sealed record Effect;

    private sealed class EffectHandler(TestRepositoryDbContext db, List<string> seen) : IDomainEventHandler<Effect>
    {
        public Task HandleAsync(Effect domainEvent, CancellationToken cancellationToken)
        {
            seen.Add("handled");
            db.Add(new HardDeleteRow { Title = "effect" });
            return Task.CompletedTask;
        }
    }

    private sealed class AbortHandler(IUnitOfWorkManager manager, List<string> seen) : IDomainEventHandler<Effect>
    {
        public Task HandleAsync(Effect domainEvent, CancellationToken cancellationToken)
        {
            seen.Add("aborted");
            Assert.Throws<TransactionRollbackOnlyException>(() => manager.Current!.Abort());
            return Task.CompletedTask;
        }
    }

    private sealed class SaveCallback : SaveChangesInterceptor
    {
        public Func<DbContext, Task>? Saved { get; set; }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (Saved is not null) await Saved(eventData.Context!);
            return result;
        }
    }

    private sealed class LifecycleObserver : SaveTransactionObserver
    {
        public Func<Task>? Starting { get; set; }
        public Func<Task>? Committing { get; set; }
        public Func<Task>? Committed { get; set; }

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Starting is not null) await Starting();
            return await base.TransactionStartingAsync(connection, eventData, result, cancellationToken);
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Committing is not null) await Committing();
            return await base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => Committed?.Invoke() ?? Task.CompletedTask;
    }
}
