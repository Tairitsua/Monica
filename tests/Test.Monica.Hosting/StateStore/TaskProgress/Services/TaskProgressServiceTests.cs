using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Providers.Memory;
using Monica.StateStore.TaskProgress;
using Monica.Testing.Hosting;
using StackExchange.Redis;
using Xunit;

namespace Test.Monica.StateStore.TaskProgress.Services;

public sealed class TaskProgressServiceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task StartAsync_WhenIdIsKnown_ShouldPublishOnceAndRejectTakeover()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var service = scope.Resolve<ITaskProgressService>();
        var id = Guid.NewGuid();
        Assert.Null(await service.GetAsync(id, ct));
        await using var run = await service.StartAsync(id, ct);
        var initial = await service.GetAsync(id, ct);
        Assert.Equal(run.Current, initial);
        Assert.Null(initial!.Outcome);
        Assert.Equal(id, run.RunId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(id, ct));

        run.Report(new(42, 42, "Upload"));
        var published = await run.FlushAsync(ct);
        Assert.Null(published.Outcome);
        Assert.Equal(42, published.Update.Completed);
        var final = await run.FinishAsync(ProgressOutcome.Failed, "Upload failed", ct);
        Assert.Equal(ProgressOutcome.Failed, final.Outcome);
        Assert.Equal(new ProgressUpdate(42, 42, "Upload", "Upload failed"), final.Update);
        Assert.Equal(final, await service.GetAsync(id, ct));
        Assert.True(final.Revision > published.Revision);
        Assert.Null(published.Update.Message);
        Assert.Null(initial.Update.Completed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(id, ct));
        Assert.Throws<InvalidOperationException>(() => run.Report(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.FinishAsync(ProgressOutcome.Succeeded, cancellationToken: ct).AsTask());
        Assert.Equal(final, await service.GetAsync(id, ct));
    }

    [Fact]
    public async Task Report_WhenBurstIsFlushed_ShouldCoalesceAndReplaceTheWholeObservation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new RecordingStore(cache);
        await using var app = await new Factory(store).CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var progress = scope.Resolve<ITaskProgressService>();
        await using var run = await progress.StartAsync(cancellationToken: ct);
        IProgress<ProgressUpdate> writer = run;
        for (var i = 1; i <= 100_000; i++) writer.Report(new(i, 100_000, "Writing"));

        var confirmed = await run.FlushAsync(ct);
        Assert.Equal(100_000, confirmed.Update.Completed);
        Assert.Equal(confirmed, await progress.GetAsync(run.RunId, ct));
        writer.Report(new(Phase: "Compressing"));
        Assert.Null(run.Current.Update.Total);
        Assert.Null(run.Current.Update.Completed);
        var terminal = await run.FinishAsync(ProgressOutcome.Succeeded, cancellationToken: ct);
        Assert.Equal(new ProgressUpdate(Phase: "Compressing"), terminal.Update);
        Assert.Equal(terminal, await progress.GetAsync(run.RunId, ct));
        Assert.InRange(store.Writes, 2, 3);
        Assert.Equal(TimeSpan.FromMinutes(7), store.LastRetention);
    }

    [Theory]
    [InlineData(ProgressOutcome.Cancelled)]
    [InlineData(ProgressOutcome.Succeeded)]
    public async Task FinishAsync_WhenAutomaticWriteIsInFlight_ShouldPublishTerminalRevisionLast(ProgressOutcome outcome)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new RecordingStore(cache) { Pause = true };
        await using var app = await new Factory(store).CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var service = scope.Resolve<ITaskProgressService>();
        await using var run = await service.StartAsync(cancellationToken: ct);
        run.Report(new(1, 10));
        await store.Saving.Task.WaitAsync(Timeout, ct);
        run.Report(new(2, 10));
        var finish = run.FinishAsync(outcome, cancellationToken: ct).AsTask();
        var waiting = !finish.IsCompleted;
        store.Release.TrySetResult();
        var final = await finish.WaitAsync(Timeout, ct);
        Assert.True(waiting);
        Assert.Equal(outcome, final.Outcome);
        Assert.Equal(2, final.Update.Completed);
        Assert.Equal(final, await service.GetAsync(run.RunId, ct));
        Assert.Equal(2, store.Writes);
    }

    [Fact]
    public async Task Report_WhenAutomaticSaveFailsDuringNewReports_ShouldPublishLatestValue()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new RecordingStore(cache) { Pause = true };
        await using var app = await new Factory(store).CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var service = scope.Resolve<ITaskProgressService>();
        await using var run = await service.StartAsync(cancellationToken: ct);
        run.Report(new(1));
        await store.Saving.Task.WaitAsync(Timeout, ct);
        run.Report(new(2));
        store.Release.SetException(new IOException("Write failed"));
        await store.Saved.Task.WaitAsync(Timeout, ct);
        Assert.Equal(run.Current, await service.GetAsync(run.RunId, ct));
    }

    [Fact]
    public async Task DisposeAsync_WhenResultIsMissing_ShouldRecordInterruptionAndPreserveOriginalException()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var progress = scope.Resolve<ITaskProgressService>();
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<FormatException>(async () =>
        {
            await using var run = await progress.StartAsync(id, ct);
            run.Report(new(0, 0));
            throw new FormatException();
        });
        Assert.Equal(ProgressOutcome.Interrupted, (await progress.GetAsync(id, ct))!.Outcome);
        await using var retry = await progress.StartAsync(cancellationToken: ct);
        retry.Report(new(0, 0));
        Assert.Equal(ProgressOutcome.Succeeded, (await retry.FinishAsync(ProgressOutcome.Succeeded, cancellationToken: ct)).Outcome);
        Assert.NotEqual(id, retry.RunId);
    }

    [Fact]
    public async Task FinishAsync_WhenPublicationFails_ShouldExposeFailureAndKeepChosenOutcome()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new RecordingStore(cache) { Fail = true };
        await using var app = await new Factory(store).CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var service = scope.Resolve<ITaskProgressService>();
        var run = await service.StartAsync(cancellationToken: ct);
        await using (run)
        {
            await Assert.ThrowsAsync<IOException>(() => run.FlushAsync(ct).AsTask());
            await Assert.ThrowsAsync<IOException>(() => run.FinishAsync(ProgressOutcome.Succeeded, cancellationToken: ct).AsTask());
        }
        Assert.Equal(ProgressOutcome.Succeeded, run.Current.Outcome);
        Assert.Equal(2, store.Writes);
        Assert.Null((await service.GetAsync(run.RunId, ct))!.Outcome);
    }

    [Fact]
    [Trait("Category", "ExternalRedis")]
    public async Task GetAsync_WhenTwoHostsShareRedis_ShouldObserveTheWriterAcrossExpiry()
    {
        var endpoint = Environment.GetEnvironmentVariable("MONICA_LEASE_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(endpoint)) Assert.Skip("Set MONICA_LEASE_TEST_REDIS to a disposable Redis instance.");
        var ct = TestContext.Current.CancellationToken;
        using var connection = await ConnectionMultiplexer.ConnectAsync(endpoint);
        var factory = new RedisFactory(connection, $"progress-test:{Guid.NewGuid():N}");
        await using var first = await factory.CreateAsync(cancellationToken: ct);
        await using var second = await factory.CreateAsync(cancellationToken: ct);
        var writer = first.Services.GetRequiredService<ITaskProgressService>();
        var observer = second.Services.GetRequiredService<ITaskProgressService>();
        await using var run = await writer.StartAsync(cancellationToken: ct);
        Assert.Equal(run.Current, await observer.GetAsync(run.RunId, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => observer.StartAsync(run.RunId, ct));

        run.Report(new(5_000_000_000, Phase: "Reading"));
        var published = await run.FlushAsync(ct);
        Assert.Equal(published, await observer.GetAsync(run.RunId, ct));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        while (await observer.GetAsync(run.RunId, timeout.Token) is not null)
            await Task.Delay(50, timeout.Token);

        var final = await run.FinishAsync(ProgressOutcome.Failed, "Upload failed", ct);
        Assert.Equal(final, await observer.GetAsync(run.RunId, ct));
    }

    private sealed class RedisFactory(IConnectionMultiplexer connection, string prefix)
        : MonicaTestApplicationFactory<TaskProgressServiceTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder monica)
        {
            monica.AddStateStore()
                .UseRedisStateStoreProvider(options => options.KeyPrefix = prefix);
            monica.AddTaskProgress(options => options.Retention = TimeSpan.FromSeconds(2)).UseDistributedStorage();
        }

        // Default test seams would replace Redis with a separate in-memory store per host.
        protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton(connection);
    }

    private sealed class Factory(IMemoryStateStore? store = null) : MonicaTestApplicationFactory<TaskProgressServiceTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder monica)
        {
            monica.AddTaskProgress(options => options.Retention = TimeSpan.FromMinutes(7));
            if (store is not null)
                monica.AddStateStore().ConfigureStateStoreServices(services => services.AddSingleton(store));
        }
    }

    private sealed class RecordingStore(IMemoryCache cache)
        : MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance)
    {
        public TaskCompletionSource Saving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Saved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Pause { get; init; }
        public bool Fail { get; init; }
        public int Writes { get; private set; }
        public TimeSpan? LastRetention { get; private set; }

        public override async Task SaveStateAsync<T>(string key, T value, CancellationToken cancellationToken = default,
            TimeSpan? ttl = null)
        {
            Writes++;
            if (Fail) throw new IOException("Storage unavailable");
            if (Pause && Saving.TrySetResult()) await Release.Task.WaitAsync(Timeout, cancellationToken);
            await base.SaveStateAsync(key, value, cancellationToken, ttl);
            LastRetention = ttl;
            Saved.TrySetResult();
        }
    }
}
