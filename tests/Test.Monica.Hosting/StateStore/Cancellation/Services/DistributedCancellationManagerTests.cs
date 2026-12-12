using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Cancellation.Services;
using Monica.StateStore.Providers.Memory;
using Monica.StateStore.TaskProgress.Models;
using Monica.StateStore.TaskProgress.Services;
using Monica.Testing.Doubles;
using Xunit;

namespace Test.Monica.StateStore.Cancellation.Services;

public sealed class DistributedCancellationManagerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrCreateTokenAsync_WhenAnEmptyReadFinishesLate_ShouldHonorTheWinningToken(bool remoteWinner)
    {
        const string key = "first-create";
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new DelayedReadStore(cache);
        var manager = CreateManager(store);
        var winner = remoteWinner ? CreateManager(store) : manager;

        var pending = manager.GetOrCreateTokenAsync(key, ct);
        await store.FirstRead.Task.WaitAsync(ct);
        var active = await winner.GetOrCreateTokenAsync(key, ct);
        var persisted = await store.ExistAsync("DistributedCancellation:" + key, ct);
        if (remoteWinner)
        {
            await winner.CancelTokenAsync(key, ct);
        }

        store.Resume.SetResult();
        var late = await pending;
        if (!remoteWinner)
        {
            await winner.CancelTokenAsync(key, ct);
            late.Should().Be(active);
        }

        persisted.Should().BeTrue();
        active.IsCancellationRequested.Should().BeTrue();
        late.IsCancellationRequested.Should().BeTrue();
        (await manager.IsCancelledAsync(key, ct)).Should().BeTrue();
    }

    [Fact]
    public async Task GetOrCreateTokenAsync_WhenTheFirstReadFails_ShouldRetryWithoutAnUninitializedLocalToken()
    {
        const string key = "failed-first-read";
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new DelayedReadStore(cache);
        var manager = CreateManager(store);

        var pending = manager.GetOrCreateTokenAsync(key, ct);
        store.Resume.SetException(new IOException("First read failed."));
        await Assert.ThrowsAsync<IOException>(() => pending);

        var token = await manager.GetOrCreateTokenAsync(key, ct);
        (await store.ExistAsync("DistributedCancellation:" + key, ct)).Should().BeTrue();
        await manager.DeleteTokenAsync(key, ct);
        token.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task ResetTokenAsync_WhenKeyIsNew_ShouldCreateSharedStateBeforeProgressStarts()
    {
        const string key = "new-progress";
        var store = new InMemoryDistributedStateStore();
        var manager = CreateManager(store);
        using var progressService = new TaskProgressService(store, manager, NullLogger<TaskProgressService>.Instance);
        try
        {
            await manager.ResetTokenAsync(key, TestContext.Current.CancellationToken);

            // Reset must establish a live shared token, not only a local source that polling treats as deleted.
            (await store.ExistAsync("DistributedCancellation:" + key, TestContext.Current.CancellationToken)).Should().BeTrue();
            var progress = await progressService.CreateTaskProgressAsync(key, options => options.TotalSteps = 100);
            await progress.UpdateStatusAsync(1, "Started");
            progress.CancellationToken.IsCancellationRequested.Should().BeFalse();
            await progress.CompleteTaskAsync("Completed");
        }
        finally
        {
            await manager.DeleteTokenAsync(key, TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResetTokenAsync_WhenTokenIsNewOrCancelled_ShouldAllowRemoteCancellation(bool cancelPrevious)
    {
        const string key = "cross-instance-progress";
        var store = new InMemoryDistributedStateStore();
        var writer = CreateManager(store);
        var remote = CreateManager(store);
        try
        {
            if (cancelPrevious)
            {
                var previous = await writer.GetOrCreateTokenAsync(key, TestContext.Current.CancellationToken);
                await writer.CancelTokenAsync(key, TestContext.Current.CancellationToken);
                previous.IsCancellationRequested.Should().BeTrue();
            }

            await writer.ResetTokenAsync(key, TestContext.Current.CancellationToken);
            var token = await writer.GetOrCreateTokenAsync(key, TestContext.Current.CancellationToken);
            token.IsCancellationRequested.Should().BeFalse();
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => cancelled.TrySetResult());

            await remote.CancelTokenAsync(key, TestContext.Current.CancellationToken);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            token.IsCancellationRequested.Should().BeTrue();
            (await writer.IsCancelledAsync(key, TestContext.Current.CancellationToken)).Should().BeTrue();
        }
        finally
        {
            await writer.DeleteTokenAsync(key, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task CreateOrResumeTaskProgressAsync_WhenCompletedIdIsReused_ShouldObserveCancellationInNewRun()
    {
        const string key = "completed-progress";
        var store = new InMemoryDistributedStateStore();
        var writer = CreateManager(store);
        var remote = CreateManager(store);
        using var service = new TaskProgressService(store, writer, NullLogger<TaskProgressService>.Instance);
        try
        {
            var first = await service.CreateOrResumeTaskProgressAsync(key, options => options.TotalSteps = 100);
            await first.CompleteTaskAsync("First run completed");

            var second = await service.CreateOrResumeTaskProgressAsync(key, options => options.TotalSteps = 100);
            await second.UpdateStatusAsync(1, "New run started");
            second.IsCancelled.Should().BeFalse();
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = second.CancellationToken.Register(() => cancelled.TrySetResult());

            await remote.CancelTokenAsync(key, TestContext.Current.CancellationToken);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            second.IsCancelled.Should().BeTrue();
        }
        finally
        {
            await writer.DeleteTokenAsync(key, TestContext.Current.CancellationToken);
        }
    }

    private sealed class DelayedReadStore(IMemoryCache cache)
        : MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance)
    {
        public TaskCompletionSource FirstRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<T?> GetStateAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : default
        {
            var value = await base.GetStateAsync<T>(key, cancellationToken);
            if (FirstRead.TrySetResult())
            {
                await Resume.Task.WaitAsync(cancellationToken);
            }

            return value;
        }
    }

    private static DistributedCancellationManager CreateManager(IStateStore store)
        => new(store, NullLogger<DistributedCancellationManager>.Instance,
            Options.Create(new ModuleCancellationManagerOption { PollingIntervalMs = 10 }));
}
