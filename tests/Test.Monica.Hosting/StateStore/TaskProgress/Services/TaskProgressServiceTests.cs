using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.StateStore.Cancellation.Abstractions;
using Monica.StateStore.Cancellation.Services;
using Monica.StateStore.Providers.Memory;
using Monica.StateStore.TaskProgress.Models;
using Monica.StateStore.TaskProgress.Services;
using NSubstitute;
using Xunit;

namespace Test.Monica.StateStore.TaskProgress.Services;

public sealed class TaskProgressServiceTests
{
    [Fact]
    public async Task CreateOrResumeTaskProgressAsync_WhenResetFails_ShouldStillCreateAndPersistProgress()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var cancellation = Substitute.For<ICancellationManager>();
        cancellation.ResetTokenAsync("fresh", Arg.Any<CancellationToken>()).Returns(Task.FromException(new IOException("reset failed")));
        using var service = new TaskProgressService(new PausedStatusStore(cache), cancellation,
            NullLogger<TaskProgressService>.Instance);

        var progress = await service.CreateOrResumeTaskProgressAsync("fresh");

        await cancellation.Received(1).ResetTokenAsync("fresh", Arg.Any<CancellationToken>());
        Assert.Equal("fresh", progress.TaskId);
        Assert.NotNull(await service.GetTaskProgressStatusAsync("fresh"));
    }

    [Fact]
    public async Task AutoUpdate_WhenOneWriteFails_ShouldContinueOnTheNextTick()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new PausedStatusStore(cache);
        using var service = CreateService(store);
        var progress = await service.CreateTaskProgressAsync("retry", Configure);
        await progress.UpdateStatusAsync(1);
        await store.Saving.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await progress.UpdateStatusAsync(2);
        store.Release.SetException(new IOException("write failed"));

        await store.NextStepSaved.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(2, (await service.GetTaskProgressStatusAsync("retry"))!.CurrentStep);
        await progress.CompleteTaskAsync();
    }

    [Theory]
    [InlineData(-TimeSpan.TicksPerMillisecond)]
    [InlineData(0L)]
    [InlineData(TimeSpan.TicksPerMillisecond - 1)]
    [InlineData((long)uint.MaxValue * TimeSpan.TicksPerMillisecond)]
    public async Task CreateTaskProgressAsync_WhenThePeriodIsOutOfRange_ShouldRejectItBeforePersisting(long ticks)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var service = CreateService(new PausedStatusStore(cache));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.CreateTaskProgressAsync(
            "invalid", setting => setting.AutoUpdateDuration = TimeSpan.FromTicks(ticks)));

        Assert.Null(await service.GetTaskProgressStatusAsync("invalid"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoUpdate_WhenFinishingDuringASave_ShouldPersistTerminalStatusAndRetentionLast(bool cancel)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new PausedStatusStore(cache);
        using var service = CreateService(store);
        var progress = await service.CreateTaskProgressAsync("finish", Configure);
        await progress.UpdateStatusAsync(1);
        await store.Saving.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var finish = cancel ? progress.CancelTaskAsync() : progress.CompleteTaskAsync();
        var waiting = !finish.IsCompleted;
        var cancellationSignalled = progress.CancellationToken.IsCancellationRequested;
        store.Release.SetResult();
        await finish;

        Assert.True(waiting);
        Assert.Equal(cancel, cancellationSignalled);
        var status = await service.GetTaskProgressStatusAsync(progress.TaskId);
        Assert.NotNull(status);
        Assert.Equal(cancel, status.IsCancelled);
        Assert.Equal(cancel ? 1 : progress.Setting.TotalSteps, status.CurrentStep);
        Assert.Equal(progress.Setting.CompletedTimeToLive, store.LastStatusTtl);
    }

    [Fact]
    public async Task CreateOrResumeTaskProgressAsync_WhenAnAutomaticSaveIsPending_ShouldReadItAndFollowTheNewInstance()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new PausedStatusStore(cache);
        using var service = CreateService(store);
        var progress = await service.CreateTaskProgressAsync("resume", Configure);
        await progress.UpdateStatusAsync(1);
        await store.Saving.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var resume = service.CreateOrResumeTaskProgressAsync(progress.TaskId);
        store.Release.SetResult();
        var resumed = await resume;

        Assert.Equal(1, resumed.Status.CurrentStep);
        await resumed.UpdateStatusAsync(2);
        await store.NextStepSaved.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await resumed.CompleteTaskAsync();
    }

    private static void Configure(TaskProgressSetting setting)
    {
        setting.UseDistributedTaskProgress = true;
        setting.AutoUpdateDuration = TimeSpan.FromMilliseconds(10);
    }

    private static TaskProgressService CreateService(PausedStatusStore store) =>
        new(store, new InMemoryCancellationManager(NullLogger<InMemoryCancellationManager>.Instance),
            NullLogger<TaskProgressService>.Instance);

    private sealed class PausedStatusStore(IMemoryCache cache)
        : MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance)
    {
        public TaskCompletionSource Saving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource NextStepSaved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TimeSpan? LastStatusTtl { get; private set; }

        public override async Task SaveStateAsync<T>(string key, T value, CancellationToken cancellationToken = default,
            TimeSpan? ttl = null)
        {
            if (value is not TaskProgressStatus status)
            {
                await base.SaveStateAsync(key, value, cancellationToken, ttl);
                return;
            }

            // Capture the write before blocking so later mutations cannot change its contents.
            var snapshot = new TaskProgressStatus(status.TotalSteps, status.Id)
            {
                CurrentStep = status.CurrentStep,
                IsCancelled = status.IsCancelled
            };
            if (snapshot.CurrentStep == 1 && Saving.TrySetResult())
            {
                await Release.Task.WaitAsync(cancellationToken);
            }

            await base.SaveStateAsync(key, snapshot, cancellationToken, ttl);
            LastStatusTtl = ttl;
            if (snapshot.CurrentStep == 2) NextStepSaved.TrySetResult();
        }
    }
}
