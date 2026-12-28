using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.Modularity.Extensions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.Modules;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Outbox.Services;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.JobScheduler.Stores.External;

[Trait("Category", "ExternalDatabase")]
[Collection(ExternalSchedulerDatabaseCollection.NAME)]
public sealed partial class ExternalOutboxLeaseTests
{
    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task Cleanup_WithInboxRetention_ShouldDeleteOnlyExpiredCompositeKeys(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(provider, token);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            using var host = CreateHost(fixture.Database, TimeProvider.System, new OutboxCommands(), worker: false,
                inbox: true, configureOutbox: options =>
                {
                    options.InboxRetention = TimeSpan.FromDays(30);
                    options.CleanupBatchSize = 2;
                });
            await CreateOutboxSchemaAsync(host, token);
            await using (var db = await Factory(host).CreateDbContextAsync(token))
            {
                var now = DateTime.UtcNow;
                for (var i = 0; i < 5; i++)
                    db.Add(new InboxReceipt
                    {
                        Consumer = $"reader-{i}", Source = "native", MessageId = "same-id",
                        ReceivedAtUtc = i == 0 ? now : now.AddDays(-40)
                    });
                await db.SaveChangesAsync(token);
            }

            Assert.Equal(4, await Dispatcher(host).CleanupAsync(token));
            await using var verification = await Factory(host).CreateDbContextAsync(token);
            Assert.Equal("reader-0", (await verification.Set<InboxReceipt>().SingleAsync(token)).Consumer);
        });
    }

    [Fact]
    public async Task Cleanup_WhenItsTransactionIsBlocked_ShouldAllowDeliveryOnAnotherNativeConnection()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(ExternalSchedulerDatabase.POSTGRES, token);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            var commands = new OutboxCommands { BlockDelete = true };
            using var host = CreateHost(fixture.Database, TimeProvider.System, commands, worker: false);
            await CreateOutboxSchemaAsync(host, token);
            await SeedAsync(host, DateTimeOffset.UtcNow, 1, pending: true, token);
            var dispatcher = host.Services.GetRequiredService<OutboxDispatcher<ExternalOutboxContext>>();
            var cleaning = dispatcher.CleanupAsync(token);
            try
            {
                await commands.DeleteEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                Assert.Equal(1, await dispatcher.DrainAsync(1, token).WaitAsync(TimeSpan.FromSeconds(3), token));
                Assert.False(cleaning.IsCompleted);
            }
            finally
            {
                commands.AllowDelete.TrySetResult();
                await cleaning;
            }
            Assert.Equal(1, await cleaning);
        });
    }

    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task Cleanup_ConcurrentHosts_ShouldDeleteExpiredRowsOnceAndPreservePending(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(provider, token);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            using var host = CreateHost(fixture.Database, TimeProvider.System, new OutboxCommands(), false,
                configureOutbox: options => options.CleanupBatchSize = 20);
            await CreateOutboxSchemaAsync(host, token);
            await SeedAsync(host, DateTimeOffset.UtcNow, 240, pending: true, token);
            var counts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Dispatcher(host).CleanupAsync(token)));
            Assert.Equal(240, counts.Sum());
            Assert.Null(Assert.Single(await ReadDeliveryAsync(host, token)).DeliveredAtUtc);
        });
    }

    private static IHost CreateHost(ExternalSchedulerDatabase database, TimeProvider time, OutboxCommands commands, bool worker,
        ExternalStoreCommandCounter? allCommands = null,
        IEventTransport? transport = null, Action<RepositoryOutboxOptions>? configureOutbox = null,
        Action<DbContextOptionsBuilder>? configureDbContext = null, bool inbox = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.AddMonica(monica =>
        {
            monica.AddEventBus(options => options.DisableAutoDiscovery = true).UseNoOp();
            monica.AddRepository().AddDbContext<ExternalOutboxContext>(
                options =>
                {
                    database.ConfigureDbContext(options);
                    configureDbContext?.Invoke(options);
                    options.AddInterceptors(commands);
                    if (allCommands is not null) options.AddInterceptors(allCommands.Interceptors);
                }, inbox ? DbContextProviderType.UnitOfWork : DbContextProviderType.Default)
                .AddOutbox<ExternalOutboxContext>(options =>
                {
                    options.EnableWorker = worker;
                    options.CleanupInterval = TimeSpan.FromMinutes(1);
                    configureOutbox?.Invoke(options);
                });
            if (inbox) monica.AddRepository().AddInbox<ExternalOutboxContext>();
        });
        if (inbox)
        {
            builder.Services.AddSingleton<ReceiptProbe>();
            builder.Services.AddTransient<ReceiptHandler>();
        }
        builder.Services.AddMonicaTestSeams();
        if (transport is not null)
        {
            builder.Services.RemoveAll<IEventTransport>();
            builder.Services.AddSingleton(transport);
        }
        builder.Services.AddSingleton(time);
        return builder.Build();
    }

    private static IDbContextFactory<ExternalOutboxContext> Factory(IHost host) =>
        host.Services.GetRequiredService<IDbContextFactory<ExternalOutboxContext>>();

    private static async Task CreateOutboxSchemaAsync(IHost host, CancellationToken token)
    {
        await using var db = await Factory(host).CreateDbContextAsync(token);
        var script = db.Database.GenerateCreateScript();
        Assert.DoesNotContain("CREATE TABLE \"MonicaLeases\"", script, StringComparison.Ordinal);
        await db.Database.ExecuteSqlRawAsync(script, token);
    }

    private static async Task SeedAsync(IHost host, DateTimeOffset now, int expired, bool pending, CancellationToken token)
    {
        await using var db = await Factory(host).CreateDbContextAsync(token);
        // Only this fixture-owned disposable database is reset. Avoid accumulating dead tuples across repetitions.
        await db.Database.ExecuteSqlRawAsync("TRUNCATE TABLE \"MonicaOutbox\"", token);
        var retained = pending ? 0 : 12000;
        db.AddRange(Enumerable.Range(0, expired + retained + (pending ? 1 : 0)).Select(index => new OutboxMessage
        {
            MessageId = $"message-{index}", Source = "lease-test", EventName = "lease.test", TopicName = "lease.test",
            Body = new byte[512],
            CreatedAtUtc = now.UtcDateTime.AddDays(-10),
            DeliveredAtUtc = index < expired ? now.UtcDateTime.AddDays(-8) : index < expired + retained ? now.UtcDateTime : null
        }));
        await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("ANALYZE \"MonicaOutbox\"", token);
    }

    // The pre-refactor bounded cleanup algorithm, kept only as a measurement baseline; production has one implementation.
    public sealed class ExternalOutboxContext(DbContextOptions<ExternalOutboxContext> options, IServiceProvider services)
        : RepositoryDbContext<ExternalOutboxContext>(options, services);

    private sealed class OutboxCommands : DbCommandInterceptor
    {
        public bool BlockDelete { get; set; }
        public TaskCompletionSource DeleteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowDelete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE", StringComparison.Ordinal)
                && command.CommandText.Contains("MonicaOutbox", StringComparison.Ordinal))
            {
                if (BlockDelete)
                {
                    DeleteEntered.TrySetResult();
                    await AllowDelete.Task.WaitAsync(cancellationToken);
                }
            }
            return result;
        }
    }
}
