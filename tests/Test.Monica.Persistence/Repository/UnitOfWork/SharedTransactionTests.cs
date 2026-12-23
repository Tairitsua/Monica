using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Repository.Persistence.Services;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Inbox.Annotations;
using Monica.Repository.Inbox.Models;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Test.Monica.Repository.Persistence;
using Test.Monica.Repository.Hosting;
using Xunit;

namespace Test.Monica.Repository.UnitOfWork;

public sealed class SharedTransactionTests
{
    [Fact]
    public async Task RunAsync_WhenNestedWorkResolvesAnotherManager_ShouldRejectBeforeItCanCommitIndependently()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new RepositoryScenarioFactory(outbox: false).CreateAsync(cancellationToken: token);
        await using var parent = app.CreateScope(token);
        var manager = parent.Resolve<IUnitOfWorkManager>();
        var attempted = false;

        await manager.RunAsync(async () =>
        {
            await using var child = app.CreateScope(token);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                child.Resolve<IUnitOfWorkManager>().RunAsync(() =>
                {
                    attempted = true;
                    child.Resolve<TestRepositoryDbContext>().HardDeleteRows.Add(new HardDeleteRow { Title = "detached" });
                    return Task.CompletedTask;
                }, cancellationToken: token));
            Assert.Contains("scope", error.Message);
            Assert.Contains("ApiTransaction.Independent", error.Message);
            Assert.False(attempted);
            Assert.Same(parent.ServiceProvider, parent.Resolve<ExecutionScopeContext>().Services);
        }, new UnitOfWorkScopeOptions([]), token);

        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) => Assert.Empty(await db.HardDeleteRows.ToListAsync(ct)), token);
    }

    [Fact]
    public async Task AbortCurrentUnitOfWork_WhenProviderFails_ShouldRejectCommitEvenWhenCaught()
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        using var host = CreateHost(connection, connection);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var failure = new InvalidOperationException("Failed native write");
        db.AbortCurrentUnitOfWork("BulkOperation", failure);
        await db.Database.EnsureCreatedAsync(token);

        var rejected = await Assert.ThrowsAsync<TransactionRollbackOnlyException>(() =>
            manager.RunAsync(async () =>
            {
                db.Add(new HardDeleteRow { Title = "rolled back" });
                await manager.Current!.FlushAsync(token);
                Assert.Throws<TransactionRollbackOnlyException>(() => db.AbortCurrentUnitOfWork("BulkOperation", failure));
            }, new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext)]), token));

        Assert.Same(failure, rejected.InnerException);
        Assert.Equal("BulkOperation", rejected.FirstFailure.Source);
        Assert.Equal(typeof(TestRepositoryDbContext).FullName, rejected.FirstFailure.DbContextType);
        await using var verify = host.Services.CreateAsyncScope();
        Assert.Empty(await verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().HardDeleteRows.ToListAsync(token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_WhenContextsShareConnection_ShouldUseOneAtomicTransaction(bool fail)
    {
        var token = TestContext.Current.CancellationToken;
        var database = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        await using var keeper = new SqliteConnection(database);
        await keeper.OpenAsync(token);
        await using var app = await new ConnectionFactory(database).CreateAsync(cancellationToken: token);
        await using (var setup = app.CreateScope(token))
            await setup.Resolve<TestRepositoryDbContext>().Database.EnsureCreatedAsync(token);

        await using (var operation = app.CreateScope(token))
        {
            var manager = operation.Resolve<IUnitOfWorkManager>();
            var execute = () => manager.RunAsync(async () =>
            {
                var first = operation.Resolve<TestRepositoryDbContext>();
                var second = operation.Resolve<SecondDbContext>();
                first.Add(new HardDeleteRow { Title = "first" });
                second.Add(new HardDeleteRow { Title = "second" });
                await manager.Current!.FlushAsync(token);
                if (fail) throw new ApplicationException();
            }, new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext), typeof(SecondDbContext)]), token);
            if (fail) await Assert.ThrowsAsync<ApplicationException>(execute);
            else await execute();
        }

        await using var verify = app.CreateScope(token);
        Assert.Equal(fail ? 0 : 2, await verify.Resolve<TestRepositoryDbContext>().HardDeleteRows.CountAsync(token));
    }

    [Fact]
    public async Task RunAsync_WhenConnectionsAreIndependent_ShouldRejectBeforeHandler()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new ConnectionFactory("Data Source=:memory:", separate: true)
            .CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var invoked = false;
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => scope.Resolve<IUnitOfWorkManager>()
            .RunAsync(() => { invoked = true; return Task.CompletedTask; },
                new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext), typeof(SecondDbContext)]), token));
        Assert.Contains("SharedConnection", error.Message);
        Assert.False(invoked);
    }

    [Fact]
    public async Task SharedConnection_WhenResolvingContexts_ShouldCreateAndDisposeOneConnectionPerScope()
    {
        var token = TestContext.Current.CancellationToken;
        var factory = new ConnectionFactory("Data Source=:memory:");
        await using var app = await factory.CreateAsync(cancellationToken: token);
        await using (var scope = app.CreateScope(token))
        {
            var contexts = scope.Resolve<IDbContextFactory<SecondDbContext>>();
            Assert.Equal(0, factory.Created);
            var first = scope.Resolve<TestRepositoryDbContext>().Database.GetDbConnection();
            Assert.Same(first, scope.Resolve<SecondDbContext>().Database.GetDbConnection());
            Assert.Equal(1, factory.Created);

            await using (var owned = await contexts.CreateDbContextAsync(token))
            await using (var other = app.CreateScope(token))
            {
                var second = other.Resolve<SecondDbContext>().Database.GetDbConnection();
                Assert.NotSame(first, second);
                Assert.NotSame(first, owned.Database.GetDbConnection());
                Assert.NotSame(second, owned.Database.GetDbConnection());
                Assert.Equal(3, factory.Created);
            }

            Assert.Equal(2, factory.Disposed);
            await first.OpenAsync(token);
        }
        Assert.Equal(3, factory.Disposed);
    }

    [Fact]
    public async Task RunAsync_WhenStoresAreAmbiguous_ShouldRequireSelection()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        using var host = CreateHost(connection, connection);
        await using var scope = host.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
            .RunAsync(() => Task.CompletedTask, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RunAsync_WhenIndependentStoreIsExplicitlySelected_ShouldCommitOnlyThatStore()
    {
        await using var first = new SqliteConnection("Data Source=:memory:");
        await using var second = new SqliteConnection("Data Source=:memory:");
        await first.OpenAsync(TestContext.Current.CancellationToken);
        await second.OpenAsync(TestContext.Current.CancellationToken);
        using var host = CreateHost(first, second, DbContextProviderType.Default);
        await using (var setup = host.Services.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            await setup.ServiceProvider.GetRequiredService<SecondDbContext>().Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }
        await using (var operation = host.Services.CreateAsyncScope())
        {
            var db = operation.ServiceProvider.GetRequiredService<SecondDbContext>();
            await operation.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().RunAsync(() =>
            {
                db.Add(new HardDeleteRow { Title = "independent" });
                return Task.CompletedTask;
            }, new UnitOfWorkScopeOptions([typeof(SecondDbContext)]), TestContext.Current.CancellationToken);
        }
        await using var verify = host.Services.CreateAsyncScope();
        Assert.Empty(await verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().HardDeleteRows.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Single(await verify.ServiceProvider.GetRequiredService<SecondDbContext>().HardDeleteRows.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_WhenMethodSelectsContext_ShouldUseSelectionUnlessScopeOptionsOverrideIt(bool overrideSelection)
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = new SqliteConnection("Data Source=:memory:");
        await using var second = new SqliteConnection("Data Source=:memory:");
        await first.OpenAsync(token);
        await second.OpenAsync(token);
        using var host = CreateHost(first, second, DbContextProviderType.Default);
        await using (var setup = host.Services.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().Database.EnsureCreatedAsync(token);
            await setup.ServiceProvider.GetRequiredService<SecondDbContext>().Database.EnsureCreatedAsync(token);
        }
        await using (var operation = host.Services.CreateAsyncScope())
        {
            var handler = new SelectedContextHandler(
                operation.ServiceProvider.GetRequiredService<TestRepositoryDbContext>(),
                operation.ServiceProvider.GetRequiredService<SecondDbContext>());
            var descriptor = ExecutionDescriptor.ForMethod<ExecutionUnit, ExecutionUnit>(
                new ExecutionPoint("test.context-selection"),
                typeof(SelectedContextHandler),
                typeof(SelectedContextHandler).GetMethod(nameof(SelectedContextHandler.ExecuteAsync)),
                isBusinessOperation: true,
                transactionMode: ExecutionTransactionMode.Automatic);
            var features = new ExecutionFeatureCollection();
            if (overrideSelection)
            {
                features.Set(new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext)]));
            }
            await operation.ServiceProvider.GetRequiredService<IExecutionPipeline>().ExecuteAsync(
                descriptor,
                ExecutionUnit.Value,
                handler,
                handler.ExecuteAsync,
                token,
                features);
        }
        await using var verify = host.Services.CreateAsyncScope();
        Assert.Equal(overrideSelection ? 1 : 0, await verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>()
            .HardDeleteRows.CountAsync(token));
        Assert.Equal(overrideSelection ? 0 : 1, await verify.ServiceProvider.GetRequiredService<SecondDbContext>()
            .HardDeleteRows.CountAsync(token));
    }

    [Fact]
    public async Task RunAsync_WhenPrimaryWasFlushedFirst_ShouldFlushLaterParticipantProjectionOnOwner()
    {
        var observer = new SaveTransactionObserver();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var host = CreateHost(connection, connection, withOutbox: true, observer: observer);
        await using (var setup = host.Services.CreateAsyncScope())
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>()
                .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await using (var operation = host.Services.CreateAsyncScope())
        {
            var services = operation.ServiceProvider;
            var manager = services.GetRequiredService<IUnitOfWorkManager>();
            await manager.RunAsync(() =>
            {
                services.GetRequiredService<TestRepositoryDbContext>().Add(new HardDeleteRow { Title = "primary" });
                services.GetRequiredService<SecondDbContext>().Add(new HardDeleteRow { Title = "secondary" });
                return Task.CompletedTask;
            }, new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext), typeof(SecondDbContext)]),
                TestContext.Current.CancellationToken);
        }
        await using var verify = host.Services.CreateAsyncScope();
        var db = verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
        Assert.Equal(2, await db.HardDeleteRows.CountAsync(TestContext.Current.CancellationToken));
        var message = Assert.Single(await db.Set<OutboxMessage>().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal("tests.notice.v1", message.EventName);
        Assert.Equal(0, observer.Savepoints);
        Assert.Equal(0, observer.Releases);
    }

    [Fact]
    public async Task FlushAsync_WhenReadOnlyRootHasSeveralParticipants_ShouldRejectBeforeAnyContextWrites()
    {
        var token = TestContext.Current.CancellationToken;
        var observer = new CommandObserver();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        using var host = CreateHost(connection, connection, withOutbox: true, observer: observer);
        await using (var setup = host.Services.CreateAsyncScope())
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().Database.EnsureCreatedAsync(token);
        observer.Commands = 0;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var manager = services.GetRequiredService<IUnitOfWorkManager>();
            await manager.RunAsync(async () =>
            {
                services.GetRequiredService<TestRepositoryDbContext>().HardDeleteRows.Add(new HardDeleteRow { Title = "no projection" });
                services.GetRequiredService<SecondDbContext>().HardDeleteRows.Add(new HardDeleteRow { Title = "with projection" });
                var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.Current!.FlushAsync(token));
                Assert.Contains("read-only root", rejected.Message);
                Assert.Equal(0, observer.Commands);
                Assert.Null(manager.Current!.FirstFailure);
            }, new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext), typeof(SecondDbContext)], IsReadOnly: true), token);
        }
        Assert.Equal(0, observer.Commands);
        await using var verify = host.Services.CreateAsyncScope();
        var db = verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
        Assert.Empty(await db.HardDeleteRows.ToListAsync(token));
        Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(token));
    }

    [Fact]
    public async Task ReceivedHandler_WhenSelectingSharedContexts_ShouldCommitInboxBusinessAndOutgoingRowsTogether()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var host = CreateHost(connection, connection, withOutbox: true, withInbox: true);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await using (var setup = host.Services.CreateAsyncScope())
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>()
                .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await using (var subscriptionScope = host.Services.CreateAsyncScope())
            await subscriptionScope.ServiceProvider.GetRequiredService<IDistributedEventBus>()
                .SubscribeAsync<SharedIncomingNotice, SharedInboxHandler>();
        EventMessage message;
        await using (var scope = host.Services.CreateAsyncScope())
            message = scope.ServiceProvider.GetRequiredService<IEventMessageFactory>().Prepare(
                typeof(SharedIncomingNotice), new SharedIncomingNotice("transactional"), EventSubscriptionScope.Distributed);
        var receiver = host.Services.GetRequiredService<IEventReceiveDispatcher>();
        await receiver.DispatchAsync(message, TestContext.Current.CancellationToken);
        await receiver.DispatchAsync(message, TestContext.Current.CancellationToken);
        await using var verify = host.Services.CreateAsyncScope();
        var db = verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
        Assert.Equal(2, await db.HardDeleteRows.CountAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.Set<InboxReceipt>().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.Set<OutboxMessage>().ToListAsync(TestContext.Current.CancellationToken));
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RunAsync_WhenAContextHasPendingChangesAndNoParticipant_ShouldRejectCompletion()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new RepositoryScenarioFactory(outbox: false).CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var db = scope.Resolve<TestRepositoryDbContext>();
        db.HardDeleteRows.Add(new HardDeleteRow { Title = "original" });
        await db.SaveChangesAsync(token);
        var row = await db.HardDeleteRows.SingleAsync(token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.Resolve<IUnitOfWorkManager>().RunAsync(() =>
            {
                row.Title = "uncommitted";
                return Task.CompletedTask;
            }, new UnitOfWorkScopeOptions([]), token));

        Assert.Contains(nameof(TestRepositoryDbContext), error.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (fresh, ct) =>
            Assert.Equal("original", (await fresh.HardDeleteRows.SingleAsync(ct)).Title), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_WhenNoTransactionHasStarted_ShouldPreventDirectSaveFromCommitting(bool asynchronous)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new RepositoryScenarioFactory(outbox: false).CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
            {
                var db = scope.Resolve<TestRepositoryDbContext>();
                db.HardDeleteRows.Add(new HardDeleteRow { Title = "uncommitted" });
                if (asynchronous) await db.SaveChangesAsync(token);
                else db.SaveChanges();
            }, new UnitOfWorkScopeOptions([]), token));

        Assert.Contains("transaction", error.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) => Assert.Empty(await db.HardDeleteRows.ToListAsync(ct)), token);
    }

    [Fact]
    public async Task RunAsync_WhenAChildSelectsADifferentContext_ShouldRejectEarlierUnownedChangesAndRollBackChild()
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        using var host = CreateHost(connection, connection);
        await using var scope = host.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var db = scope.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
        await db.Database.EnsureCreatedAsync(token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(async () =>
        {
            db.HardDeleteRows.Add(new HardDeleteRow { Title = "unowned" });
            await manager.RunAsync(async () =>
            {
                var child = scope.ServiceProvider.GetRequiredService<SecondDbContext>();
                child.HardDeleteRows.Add(new HardDeleteRow { Title = "child" });
                await child.SaveChangesAsync(token);
            }, new UnitOfWorkScopeOptions([typeof(SecondDbContext)]), token);
        }, new UnitOfWorkScopeOptions([]), token));

        Assert.Contains(nameof(TestRepositoryDbContext), error.Message);
        await using var verify = host.Services.CreateAsyncScope();
        Assert.Empty(await verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().HardDeleteRows.ToListAsync(token));
    }

    [Fact]
    public async Task RunAsync_WhenNoUnitOfWorkParticipantIsRegistered_ShouldAllowReadsWithoutTransaction()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var host = CreateHost(connection, connection,
            secondParticipation: DbContextProviderType.Default,
            withOutbox: true,
            firstParticipation: DbContextProviderType.Default);
        await using (var setup = host.Services.CreateAsyncScope())
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>()
                .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await using (var operation = host.Services.CreateAsyncScope())
        {
            var manager = operation.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var db = operation.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
            await manager.RunAsync(() => db.HardDeleteRows.CountAsync(TestContext.Current.CancellationToken),
                cancellationToken: TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task RunAsync_WhenTransactionIsOpen_ShouldStillRejectNonParticipantRead()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var host = CreateHost(connection, connection,
            secondParticipation: DbContextProviderType.Default,
            withOutbox: true,
            firstParticipation: DbContextProviderType.Default);
        await using (var setup = host.Services.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>()
                .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            await setup.ServiceProvider.GetRequiredService<SecondDbContext>()
                .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }
        await using var operation = host.Services.CreateAsyncScope();
        var manager = operation.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var nonParticipant = operation.ServiceProvider.GetRequiredService<SecondDbContext>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(
            () => nonParticipant.HardDeleteRows.CountAsync(TestContext.Current.CancellationToken),
            new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext)]),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ValidateDatabaseAccess_WhenContextIsNotSelected_ShouldRejectAndRollbackEvenWhenCaught()
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        using var host = CreateHost(connection, connection);
        await using var operation = host.Services.CreateAsyncScope();
        var manager = operation.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        await manager.RunAsync(() =>
        {
            operation.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().ValidateDatabaseAccess();
            var nonParticipant = operation.ServiceProvider.GetRequiredService<SecondDbContext>();
            Assert.Throws<InvalidOperationException>(nonParticipant.ValidateDatabaseAccess);
            Assert.Null(manager.Current!.FirstFailure);
            return Task.CompletedTask;
        }, new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext)]), token);
    }

    [Fact]
    public async Task SaveChanges_WhenSelectedContextDetachesTransaction_ShouldRejectAndRollBack()
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        using var host = CreateHost(connection, connection);
        await using (var setup = host.Services.CreateAsyncScope())
            await setup.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().Database.EnsureCreatedAsync(token);
        await using (var operation = host.Services.CreateAsyncScope())
        {
            var primary = operation.ServiceProvider.GetRequiredService<TestRepositoryDbContext>();
            var secondary = operation.ServiceProvider.GetRequiredService<SecondDbContext>();
            var manager = operation.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(async () =>
            {
                primary.Add(new HardDeleteRow { Title = "must roll back" });
                await primary.SaveChangesAsync(token);
                await secondary.Database.UseTransactionAsync(null, token);
                await Assert.ThrowsAsync<InvalidOperationException>(() => secondary.SaveChangesAsync(token));
                Assert.True(secondary.Database.AutoSavepointsEnabled);
            }, new UnitOfWorkScopeOptions([typeof(TestRepositoryDbContext), typeof(SecondDbContext)]), token));
            Assert.Contains("must be a selected participant", rejected.Message);
        }
        await using var verify = host.Services.CreateAsyncScope();
        Assert.Empty(await verify.ServiceProvider.GetRequiredService<TestRepositoryDbContext>().HardDeleteRows.ToListAsync(token));
    }

    private sealed class ConnectionFactory(string connectionString, bool separate = false)
        : MonicaTestApplicationFactory<ModuleRepository>
    {
        public int Created { get; private set; }
        public int Disposed { get; private set; }

        protected override void ConfigureMonica(IMonicaBuilder monica)
        {
            var repository = monica.AddRepository();
            var ledger = repository.SharedConnection(CreateConnection, Configure);
            var secondary = separate ? repository.SharedConnection(CreateConnection, Configure) : ledger;
            repository.AddDbContext<TestRepositoryDbContext>(ledger)
                .AddDbContext<SecondDbContext>(secondary);

            static void Configure(DbContextOptionsBuilder db, SqliteConnection connection) => db.UseSqlite(connection);
        }

        private SqliteConnection CreateConnection()
        {
            Created++;
            var connection = new SqliteConnection(connectionString);
            connection.Disposed += (_, _) => Disposed++;
            return connection;
        }
    }

    private static IHost CreateHost(SqliteConnection first, SqliteConnection second,
        DbContextProviderType secondParticipation = DbContextProviderType.UnitOfWork,
        bool withOutbox = false,
        bool withInbox = false,
        DbContextProviderType firstParticipation = DbContextProviderType.UnitOfWork,
        IInterceptor? observer = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(SharedTransactionTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Repository"), monica =>
        {
            if (withInbox) monica.ConfigureTypeDiscovery(options => options.Add(typeof(SharedInboxHandler).Assembly));
            var repository = monica.AddRepository()
                .AddDbContext<TestRepositoryDbContext>(db =>
                {
                    db.UseSqlite(first);
                    if (observer is not null) db.AddInterceptors(observer);
                }, firstParticipation)
                .AddDbContext<SecondDbContext>(db =>
                {
                    db.UseSqlite(second);
                    if (observer is not null) db.AddInterceptors(observer);
                }, secondParticipation);
            if (withOutbox)
            {
                monica.AddEventBus().UseNoOpDistributedEventBus();
                repository.AddOutbox<TestRepositoryDbContext>(options => options.EnableWorker = false);
                if (!withInbox)
                    repository.AddEntityEventProjections<SecondDbContext>(options =>
                        options.RegisterEntity<HardDeleteRow, IntegrationNotice>(row => new IntegrationNotice(row.Title)));
            }
            if (withInbox) repository.AddInbox<TestRepositoryDbContext>();
        });
        builder.Services.AddMonicaTestSeams();
        if (withInbox) builder.Services.AddScoped<SharedInboxHandler>();
        return builder.Build();
    }

    public sealed class SecondDbContext(DbContextOptions<SecondDbContext> options, IServiceProvider services)
        : RepositoryDbContext<SecondDbContext>(options, services)
    {
        public DbSet<HardDeleteRow> HardDeleteRows => Set<HardDeleteRow>();
    }

    private sealed class SelectedContextHandler(TestRepositoryDbContext first, SecondDbContext second)
    {
        [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = new[] { typeof(SecondDbContext) })]
        public Task ExecuteAsync()
        {
            first.Add(new HardDeleteRow { Title = "first" });
            second.Add(new HardDeleteRow { Title = "second" });
            return Task.CompletedTask;
        }
    }

    private sealed class CommandObserver : DbCommandInterceptor
    {
        public int Commands { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Commands++;
            return ValueTask.FromResult(result);
        }
    }
}

[EventName("tests.shared-incoming.v1")]
public sealed record SharedIncomingNotice(string Value);

[Inbox("tests.shared-handler.v1")]
public sealed class SharedInboxHandler(
    TestRepositoryDbContext primary,
    SharedTransactionTests.SecondDbContext secondary,
    IDistributedEventBus bus) : IDistributedEventHandler<SharedIncomingNotice>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic,
        DbContextTypes = new[] { typeof(TestRepositoryDbContext), typeof(SharedTransactionTests.SecondDbContext) })]
    public async Task HandleEventAsync(SharedIncomingNotice eventData, CancellationToken cancellationToken)
    {
        primary.Add(new HardDeleteRow { Title = "primary:" + eventData.Value });
        secondary.Add(new HardDeleteRow { Title = "secondary:" + eventData.Value });
        await bus.PublishAsync(new IntegrationNotice(eventData.Value), cancellationToken: cancellationToken);
    }
}
