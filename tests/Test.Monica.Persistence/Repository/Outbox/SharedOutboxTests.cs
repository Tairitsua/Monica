using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.Modules;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Repository.Outbox;

public sealed class SharedOutboxTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    [Fact]
    public async Task SharedDistributed_WhenTransportIsMissing_ShouldSkipWithoutRetryAndAnotherHostCanDeliver()
    {
        await using var database = await OpenDatabaseAsync();
        await using var capable = await new SharedFactory(database.ConnectionString, keyedTransport: true).CreateAsync(cancellationToken: Token);
        await using var incapable = await new SharedFactory(database.ConnectionString).CreateAsync(cancellationToken: Token);
        await capable.ExecuteAsync(async scope =>
        {
            var services = scope.Resolve<IServiceProvider>();
            var message = services.GetRequiredService<IEventMessageFactory>().Prepare(typeof(SharedNotice),
                new SharedNotice("keyed"), serviceKey: "special");
            await services.GetRequiredService<ITransactionalEventSink>().StageAsync(() => [message], Token);
        }, cancellationToken: Token);
        Assert.Equal(0, await incapable.DrainOutboxAsync<FirstContext>(cancellationToken: Token));
        await AssertPendingWithoutClaimAsync(incapable);
        Assert.Equal(1, await capable.DrainOutboxAsync<SecondContext>(cancellationToken: Token));
        Assert.Equal(1, capable.Services.GetRequiredService<Calls>().Transport);
    }
    [Fact]
    public async Task SharedStore_WhenKeyedProviderIsInProcess_ShouldRejectBeforeCommit()
    {
        await using var database = await OpenDatabaseAsync();
        await using var app = await new SharedFactory(database.ConnectionString).CreateAsync(cancellationToken: Token);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(async scope =>
        {
            await scope.Resolve<IServiceProvider>().GetRequiredKeyedService<IEventBus>("local")
                .PublishAsync(new SharedNotice("local"), cancellationToken: Token);
        }, cancellationToken: Token));
        Assert.Contains("cross-host", error.Message);
        await app.VerifyAsync<FirstContext>(async (db, ct) => Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Fact]
    public async Task SharedStore_WhenDefaultProviderIsInProcess_ShouldRejectComposition()
    {
        await using var database = await OpenDatabaseAsync();
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var app = await new SharedFactory(database.ConnectionString, inProcess: true)
                .CreateAsync(cancellationToken: Token);
        });
        Assert.Contains("in-process default", error.ToString());
    }

    [Fact]
    public async Task SharedWorker_WhenContextsShareOneStore_ShouldRunOneScanPerPoll()
    {
        await using var database = await OpenDatabaseAsync();
        var clock = new OutboxTestTimeProvider();
        var commands = new ScanCommands();
        await using var app = await new SharedFactory(database.ConnectionString, worker: true, clock: clock,
            commands: commands).CreateAsync(cancellationToken: Token);
        var poll = await clock.TakeDelayAsync(TimeSpan.FromSeconds(5), Token);
        _ = await clock.TakeDelayAsync(TimeSpan.FromMinutes(1), Token);
        Assert.Equal(1, commands.Scans);
        poll.Fire();
        _ = await clock.TakeDelayAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(2, commands.Scans);
    }

    private static Task AssertPendingWithoutClaimAsync(MonicaTestApplication app) => app.VerifyAsync<FirstContext>(async (db, ct) =>
    {
        var row = Assert.Single(await db.Set<OutboxMessage>().ToListAsync(ct));
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.LeaseId);
        Assert.Null(row.DeliveredAtUtc);
        Assert.Null(row.LastError);
    }, Token);

    private static async Task<SqliteConnection> OpenDatabaseAsync()
    {
        var connection = new SqliteConnection($"Data Source=shared-outbox-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync(Token);
        return connection;
    }

    private sealed class SharedFactory(string connection, bool worker = false, bool keyedTransport = false,
        bool inProcess = false, OutboxTestTimeProvider? clock = null,
        ScanCommands? commands = null) : MonicaTestApplicationFactory<FirstContext>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Repository");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddHostedService(options => options.FailFastOnStartupError = true);
            var bus = builder.AddEventBus(options => options.DisableAutoDiscovery = true);
            if (inProcess) bus.UseInProcess();
            else bus.UseNoOp().UseInProcess("local");
            var repository = builder.AddRepository()
                .AddDbContext<FirstContext>(db => db.UseSqlite(connection))
                .AddDbContext<SecondContext>(db => db.UseSqlite(connection), DbContextProviderType.Default)
                .AddDbContext<Store>(db => db.UseSqlite(connection), DbContextProviderType.Default);
            repository.AddSharedOutboxStore<Store>()
                .AddOutboxWriter<FirstContext, Store>(enableWorker: worker)
                .AddOutboxWriter<SecondContext, Store>(enableWorker: worker);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.UseTestDatabase<FirstContext>((_, options) =>
            {
                options.UseSqlite(connection);
                if (commands is not null) options.AddInterceptors(commands);
            });
            services.UseTestDatabase<SecondContext>((_, options) =>
            {
                options.UseSqlite(connection);
                if (commands is not null) options.AddInterceptors(commands);
            });
            services.AddSingleton<Calls>();
            services.UseTestDatabase<Store>((_, options) =>
            {
                options.UseSqlite(connection);
                if (commands is not null) options.AddInterceptors(commands);
            });
            if (clock is not null) services.AddSingleton<TimeProvider>(clock);
            if (keyedTransport)
            {
                services.AddSingleton(new EventTransportRegistration("special", EventTransportLocality.CrossHost));
                services.AddKeyedScoped<IEventTransport>("special",
                    (sp, _) => new CountingTransport(sp.GetRequiredService<Calls>()));
            }
        }
    }

    public sealed class Store(DbContextOptions<Store> options, IServiceProvider services)
        : RepositoryDbContext<Store>(options, services);
    public sealed class FirstContext(DbContextOptions<FirstContext> options, IServiceProvider services)
        : RepositoryDbContext<FirstContext>(options, services);
    public sealed class SecondContext(DbContextOptions<SecondContext> options, IServiceProvider services)
        : RepositoryDbContext<SecondContext>(options, services);

    [Outbox, EventName("tests.shared-notice.v1")]
    public sealed record SharedNotice(string Value);
    public sealed class Calls { public int Transport; }
    private sealed class CountingTransport(Calls calls) : IEventTransport
    {
        public Task<EventSendResult> SendAsync(EventMessage message, CancellationToken cancellationToken)
        { Interlocked.Increment(ref calls.Transport); return Task.FromResult(EventSendResult.Accepted); }
    }
    private sealed class ScanCommands : DbCommandInterceptor
    {
        private int _scans;
        public int Scans => Volatile.Read(ref _scans);
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)
                && command.CommandText.Contains("MonicaOutbox", StringComparison.Ordinal)
                && command.CommandText.Contains("LIMIT", StringComparison.Ordinal)) Interlocked.Increment(ref _scans);
            return ValueTask.FromResult(result);
        }
    }
}
