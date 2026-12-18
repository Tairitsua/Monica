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
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.ApplicationModel;

public sealed class OperationPersistenceTests
{
    [Fact]
    public async Task Receive_WhenForeignTopicHasNoRequestBinding_ShouldSelectConsumerDomainAndCommitItsReceipt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new PersistenceFactory().CreateAsync(cancellationToken: token);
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

    private sealed class PersistenceFactory : MonicaTestApplicationFactory<StoreOrder>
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
            builder.AddRepository()
                .AddRepositoryDbContext<OrderingContext>((_, db) => db.UseSqlite("Data Source=unused"))
                .AddRepositoryDbContext<OrderingHistoryContext>((_, db) => db.UseSqlite("Data Source=unused"))
                .AddInbox<OrderingContext>();
            builder.AddUnitOfWork(options => options.ForDomain(DomainId.Ordering, typeof(OrderingContext)));
        }
        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddScoped<WorkerNoticeHandler>();
            services.UseTestDatabase<OrderingContext>();
            services.UseTestDatabase<OrderingHistoryContext>();
        }
    }
}
