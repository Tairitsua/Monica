using System.Reflection;
using ApplicationModel.Domain;
using ApplicationModel.Role;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Core.Modularity.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.Modules;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.ApplicationModel;

public sealed class OperationPersistenceTests
{
    [Fact]
    public async Task Receive_WhenForeignTopicHasNoRequestBinding_ShouldSelectConsumerDomainAndCommitItsReceipt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new PersistenceFactory(current: DbContextProviderType.Default).CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        await scope.Resolve<IDistributedEventBus>().SubscribeAsync<ForeignOrderNotice, WorkerNoticeHandler>();
        var message = scope.Resolve<IEventMessageFactory>().Prepare(typeof(ForeignOrderNotice), new ForeignOrderNotice("received"),
            EventSubscriptionScope.Distributed);
        await scope.Resolve<IEventReceiveDispatcher>().DispatchAsync(message, token);
        await scope.Resolve<IEventReceiveDispatcher>().DispatchAsync(message, token);
        await app.VerifyAsync<OrderingContext>(async (db, ct) =>
        {
            Assert.Equal("received", (await db.Orders.SingleAsync(ct)).Name);
            Assert.Single(await db.Set<InboxReceipt>().ToListAsync(ct));
        }, token);
        await app.VerifyAsync<OrderingHistoryContext>(async (db, ct) => Assert.Empty(await db.Orders.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false, false, 1, 0)]
    [InlineData(true, false, 0, 1)]
    [InlineData(false, true, 0, 0)]
    public async Task Transaction_SelectsOperationDomainAndHonorsExplicitContextAndRollback(bool history, bool fail, int currentRows, int historyRows)
    {
        await using var app = await new PersistenceFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using (var scope = app.CreateScope(TestContext.Current.CancellationToken))
        {
            if (history) Assert.Equal(1, (await scope.Resolve<IOrderingCommandApi>().HistoryAsync(new(), TestContext.Current.CancellationToken)).Data);
            else if (fail) Assert.Equal(ResultStatus.InternalError, (await scope.Resolve<IOrderingCommandApi>().StoreAsync(new(true), TestContext.Current.CancellationToken)).Status);
            else Assert.Equal(1, (await scope.Resolve<IOrderingCommandApi>().StoreAsync(new(false), TestContext.Current.CancellationToken)).Data);
        }
        await app.VerifyAsync<OrderingContext>(async (db, ct) => Assert.Equal(currentRows, await db.Orders.CountAsync(ct)), TestContext.Current.CancellationToken);
        await app.VerifyAsync<OrderingHistoryContext>(async (db, ct) => Assert.Equal(historyRows, await db.Orders.CountAsync(ct)), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Transaction_WhenDomainHasOneAutomaticContext_ShouldCommitOnReturnAndRollBackOnException(bool fail, int expected)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new PersistenceFactory(mapDomain: false, history: DbContextProviderType.Default)
            .CreateAsync(cancellationToken: token);
        await using (var scope = app.CreateScope(token))
        {
            var result = await scope.Resolve<IOrderingCommandApi>().StoreAsync(new(fail), token);
            if (fail) Assert.Equal(ResultStatus.InternalError, result.Status);
            else Assert.Equal(1, result.Data);
        }
        await app.VerifyAsync<OrderingContext>(async (db, ct) => Assert.Equal(expected, await db.Orders.CountAsync(ct)), token);
        await app.VerifyAsync<OrderingHistoryContext>(async (db, ct) => Assert.Empty(await db.Orders.ToListAsync(ct)), token);
    }

    [Fact]
    public async Task CreateAsync_WhenPrimaryContextIsMissing_ShouldReportTheRegistrationBeforeHandlingCommands()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            new PersistenceFactory(current: null).CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains(nameof(OrderingContext), error.ToString());
        Assert.Contains("AddRepositoryDbContext", error.ToString());
    }

    [Fact]
    public async Task Transaction_WhenDomainIsAmbiguous_ShouldRejectImplicitSelectionAndAllowAnExplicitMethod()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new PersistenceFactory(mapDomain: false).CreateAsync(cancellationToken: token);
        await using (var scope = app.CreateScope(token))
        {
            var ran = false;
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                scope.Resolve<IExecutionPipeline>().ExecuteAsync(WorkerTransaction, ExecutionUnit.Value, null,
                    () => { ran = true; return Task.CompletedTask; }, token));
            Assert.False(ran);
            Assert.Contains("Ordering", failure.Message);
            Assert.Contains(nameof(OrderingContext), failure.Message);
            Assert.Contains(nameof(OrderingHistoryContext), failure.Message);
            Assert.Contains("ForDomain", failure.Message);
        }
        await using (var scope = app.CreateScope(token))
            Assert.Equal(1, (await scope.Resolve<IOrderingCommandApi>().HistoryAsync(new(), token)).Data);
        await app.VerifyAsync<OrderingHistoryContext>(async (db, ct) => Assert.Single(await db.Orders.ToListAsync(ct)), token);
    }

    [Fact]
    public async Task Transaction_WhenNoContextBelongsToTheDomain_ShouldAllowReadsAndRejectUnownedChanges()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new PersistenceFactory(mapDomain: false, current: DbContextProviderType.Default,
            history: DbContextProviderType.Default).CreateAsync(cancellationToken: token);
        await using (var scope = app.CreateScope(token))
        {
            await scope.Resolve<IExecutionPipeline>().ExecuteAsync(WorkerTransaction, ExecutionUnit.Value, null, async () =>
            {
                Assert.False(scope.Resolve<IExecutionTransaction>().IsActive);
                Assert.Empty(await scope.Resolve<OrderingContext>().Orders.ToListAsync(token));
            }, token);
        }
        await using (var scope = app.CreateScope(token))
            Assert.Equal(ResultStatus.InternalError, (await scope.Resolve<IOrderingCommandApi>().StoreAsync(new(false), token)).Status);
        await app.VerifyAsync<OrderingContext>(async (db, ct) => Assert.Empty(await db.Orders.ToListAsync(ct)), token);
    }

    private static readonly ExecutionDescriptor WorkerTransaction = ExecutionDescriptor.ForMethod<ExecutionUnit, ExecutionUnit>(
        new ExecutionPoint("test.consumer"), typeof(WorkerNoticeHandler), null, true, ExecutionTransactionMode.Automatic);

    private sealed class HostContext(DbContextOptions<HostContext> options, IServiceProvider services)
        : RepositoryDbContext<HostContext>(options, services);

    private sealed class PersistenceFactory(bool mapDomain = true, DbContextProviderType? current = DbContextProviderType.UnitOfWork,
        DbContextProviderType history = DbContextProviderType.UnitOfWork)
        : MonicaTestApplicationFactory<StoreOrder>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(StoreOrder).Assembly, typeof(DomainDeclaration).Assembly, typeof(OrdinaryQuery).Assembly];
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => options.AppId = "worker");
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = typeof(PersistenceManifest);
                options.Applications = new Dictionary<string, ApplicationPlacement>
                {
                    ["api"] = new() { Roles = ["ordering.api"] },
                    ["worker"] = new() { Roles = ["ordering.worker"] }
                };
            });
            builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
            builder.AddTestRouting();
            builder.AddEventBus().UseNoOpDistributedEventBus();
            var repository = builder.AddRepository()
                .AddRepositoryDbContext<HostContext>((_, _) => throw new InvalidOperationException("The host store must not be selected."))
                .AddRepositoryDbContext<OrderingHistoryContext>((_, db) => db.UseSqlite("Data Source=unused"), history);
            if (current is { } mode)
                repository.AddRepositoryDbContext<OrderingContext>((_, db) => db.UseSqlite("Data Source=unused"), mode)
                    .AddInbox<OrderingContext>();
            if (mapDomain)
                builder.AddUnitOfWork(options => options.ForDomain(DomainId.Ordering, typeof(OrderingContext)));
        }
        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddScoped<WorkerNoticeHandler>();
            if (current is not null) services.UseTestDatabase<OrderingContext>();
            services.UseTestDatabase<OrderingHistoryContext>();
        }
    }
}
