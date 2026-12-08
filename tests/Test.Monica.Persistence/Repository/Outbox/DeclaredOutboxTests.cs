using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.ApplicationRoles;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.Modules;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Outbox.Services;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;
using Test.Monica.Repository.Persistence;
using Xunit;

namespace Test.Monica.Repository.Outbox;

public sealed class DeclaredOutboxTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AutomaticWriters_ShouldProbeOneStoreAndPollWithoutOpeningAnyWriter()
    {
        await using var database = await OpenDatabaseAsync();
        var factory = new Factory(database.ConnectionString);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        _ = await factory.Clock.TakeDelayAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, factory.StoreFactoryCalls);
        Assert.Equal(0, factory.WriterContexts);
    }

    [Fact]
    public async Task QuarantinedWriter_ShouldHandPollingToTheNextRoleWithoutOpeningItsContext()
    {
        await using var database = await OpenDatabaseAsync();
        var health = new WriterHealth();
        var factory = new Factory(database.ConnectionString, health: health);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        _ = await factory.Clock.TakeDelayAsync(TimeSpan.FromSeconds(5), Token);
        await app.ExecuteAsync(async scope =>
            await scope.Resolve<IDistributedEventBus>().PublishAsync(new SharedOutboxTests.SharedNotice("handoff"),
                cancellationToken: Token), cancellationToken: Token);
        var writersAfterCommit = factory.WriterContexts;
        Assert.Equal(1, factory.StoreFactoryCalls);
        health.Faulted = true;
        await Task.WhenAll(app.Services.GetServices<IRoleLifecycleParticipant>()
            .Select(participant => participant.OnRoleQuarantinedAsync("first", Token)));
        await Assert.ThrowsAsync<RoleUnavailableException>(() =>
            app.Services.GetRequiredService<OutboxDispatcher<Writer>>().DrainAsync(1, Token));
        _ = await factory.Clock.TakeDelayAsync(TimeSpan.FromSeconds(5), Token);
        await app.VerifyAsync<Store>(async (db, ct) =>
            Assert.NotNull((await db.Set<OutboxMessage>().SingleAsync(ct)).DeliveredAtUtc), Token);
        Assert.Equal(writersAfterCommit, factory.WriterContexts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstCommit_ShouldValidateTheWriterMappingAndDispatchThroughTheStore(bool differentDatabase)
    {
        await using var database = await OpenDatabaseAsync();
        await using var other = await OpenDatabaseAsync();
        var writerConnection = (differentDatabase ? other : database).ConnectionString
            .Replace("Data Source=", "Filename=", StringComparison.OrdinalIgnoreCase);
        var factory = new Factory(database.ConnectionString, writerConnection, worker: false);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        Assert.Equal(0, factory.StoreFactoryCalls);
        Assert.Equal(0, factory.WriterContexts);
        await app.VerifyAsync<Writer>(async (db, ct) =>
            await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript(), ct), Token);

        Task CommitAsync() => app.ExecuteAsync(async scope =>
        {
            scope.Resolve<Writer>().Rows.Add(new GeneratedKeyRow { Title = "transaction" });
            await scope.Resolve<IDistributedEventBus>().PublishAsync(new SharedOutboxTests.SharedNotice("commit"), cancellationToken: Token);
        }, cancellationToken: Token);

        if (differentDatabase)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(CommitAsync);
            Assert.Contains("different physical stores", ex.Message);
            await app.VerifyAsync<Writer>(async (db, ct) => Assert.Empty(await db.Rows.ToListAsync(ct)), Token);
            await app.VerifyAsync<Store>(async (db, ct) => Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
            return;
        }

        await CommitAsync();
        await app.VerifyAsync<Writer>(async (db, ct) => Assert.Single(await db.Rows.ToListAsync(ct)), Token);
        var writersAfterCommit = factory.WriterContexts;
        Assert.Equal(1, await app.DrainOutboxAsync<OtherWriter>(cancellationToken: Token));
        await app.VerifyAsync<Store>(async (db, ct) =>
            Assert.NotNull((await db.Set<OutboxMessage>().SingleAsync(ct)).DeliveredAtUtc), Token);
        Assert.Equal(writersAfterCommit, factory.WriterContexts);
    }

    private static async Task<SqliteConnection> OpenDatabaseAsync()
    {
        var connection = new SqliteConnection($"Data Source=declared-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
        await connection.OpenAsync(Token);
        return connection;
    }

    private sealed class Factory(string connection, string? writerConnection = null, bool worker = true, WriterHealth? health = null)
        : MonicaTestApplicationFactory<Writer>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Repository");

        public readonly OutboxTestTimeProvider Clock = new();
        public int StoreFactoryCalls;
        public int WriterContexts;

        protected override void ConfigureMonica(IMonicaBuilder monica)
        {
            monica.AddHostedService(options => options.FailFastOnStartupError = true);
            monica.AddEventBus(options => options.DisableAutoDiscovery = true).UseNoOpDistributedEventBus();
            monica.AddRepository()
                .AddRepositoryDbContext<Writer>(ConfigureWriter)
                .AddRepositoryDbContext<OtherWriter>(ConfigureWriter, DbContextProviderType.Default)
                .AddRepositoryDbContext<Store>((_, db) => db.UseSqlite(connection), DbContextProviderType.Default)
                .AddOutboxWriter<Writer, Store>(enableWorker: worker)
                .AddSharedOutboxStore<Store>("application")
                .AddOutboxWriter<OtherWriter, Store>(enableWorker: worker);
        }

        private void ConfigureWriter(IServiceProvider services, DbContextOptionsBuilder db)
        {
            Interlocked.Increment(ref WriterContexts);
            db.UseSqlite(writerConnection ?? connection);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.UseTestDatabase<Store>((_, options) => options.UseSqlite(connection));
            services.AddSingleton<TimeProvider>(Clock);
            if (health is not null) services.AddSingleton<IRoleHealthStateProvider>(health);
            var factoryType = services.Last(d => d.ServiceType == typeof(IDbContextFactory<Store>)).ImplementationType!;
            services.AddSingleton<IDbContextFactory<Store>>(sp => new CountingFactory(
                (IDbContextFactory<Store>)ActivatorUtilities.CreateInstance(sp, factoryType), this));
        }
    }

    private sealed class WriterHealth : IRoleHealthStateProvider
    {
        public volatile bool Faulted;
        public bool IsRoleFaulted(string roleId) => Faulted && roleId == "first";
        public string? GetRoleId(Type implementationType, Type? registrationOwner = null)
            => implementationType == typeof(Writer) ? "first" : implementationType == typeof(OtherWriter) ? "second" : null;
        public RoleHealthSnapshot GetSnapshot(bool includeCandidateValidation = false) => throw new NotSupportedException();
    }

    private sealed class CountingFactory(IDbContextFactory<Store> inner, Factory counters) : IDbContextFactory<Store>
    {
        public Store CreateDbContext()
        {
            Interlocked.Increment(ref counters.StoreFactoryCalls);
            return inner.CreateDbContext();
        }
    }

    public sealed class Writer(DbContextOptions<Writer> options, ICachedServiceProvider services)
        : RepositoryDbContext<Writer>(options, services)
    {
        public DbSet<GeneratedKeyRow> Rows => Set<GeneratedKeyRow>();
    }

    public sealed class OtherWriter(DbContextOptions<OtherWriter> options, ICachedServiceProvider services)
        : RepositoryDbContext<OtherWriter>(options, services);

    public sealed class Store(DbContextOptions<Store> options, ICachedServiceProvider services)
        : RepositoryDbContext<Store>(options, services);
}
