using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Execution;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.Repository.Outbox.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Testing.Hosting;
using Test.Monica.Repository.Hosting;
using Test.Monica.Repository.Persistence;
using Xunit;

namespace Test.Monica.Repository.Outbox;

public sealed class OutboxWorkerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan StatusInterval = TimeSpan.FromMinutes(2);

    [Fact]
    public async Task Worker_WhenIdle_ShouldPollDeliveryWithoutRunningMaintenanceEachTime()
    {
        var time = new OutboxTestTimeProvider();
        var commands = new WorkerCommands();
        await using var app = await CreateAsync(time, commands);
        var poll = await time.TakeDelayAsync(PollInterval, Token);
        var cleanup = await time.TakeDelayAsync(CleanupInterval, Token);
        var status = await time.TakeDelayAsync(StatusInterval, Token);

        for (var i = 0; i < 3; i++)
        {
            poll.Fire();
            poll = await time.TakeDelayAsync(PollInterval, Token);
        }
        Assert.Equal(0, commands.CleanupCount);
        Assert.Equal(0, commands.StatusCount);

        status.Fire();
        _ = await time.TakeDelayAsync(StatusInterval, Token);
        Assert.Equal(1, commands.StatusCount);
        Assert.Equal(0, commands.CleanupCount);

        cleanup.Fire();
        _ = await time.TakeDelayAsync(CleanupInterval, Token);
        Assert.Equal(1, commands.CleanupCount);
        Assert.Equal(1, commands.StatusCount);
    }

    [Fact]
    public async Task Worker_WhenDeliveryBatchIsFull_ShouldContinueWithoutAnotherPollDelay()
    {
        var time = new OutboxTestTimeProvider();
        await using var app = await CreateAsync(time, new WorkerCommands());
        var poll = await time.TakeDelayAsync(PollInterval, Token);
        await PublishAsync(app, 5);

        poll.Fire();
        _ = await time.TakeDelayAsync(PollInterval, Token);

        await AssertDeliveredAsync(app, 5);
    }

    [Fact]
    public async Task Worker_WhenStatusSamplingIsBlocked_ShouldKeepDeliveringAndCancelMaintenanceOnShutdown()
    {
        var time = new OutboxTestTimeProvider();
        var commands = new WorkerCommands { BlockStatus = true };
        await using var app = await CreateAsync(time, commands);
        var poll = await time.TakeDelayAsync(PollInterval, Token);
        var status = await time.TakeDelayAsync(StatusInterval, Token);
        await PublishAsync(app, 1);

        status.Fire();
        await commands.StatusEntered.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
        poll.Fire();
        _ = await time.TakeDelayAsync(PollInterval, Token);

        await AssertDeliveredAsync(app, 1);
        Assert.False(commands.StatusExited.Task.IsCompleted);
        await app.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Token);
        Assert.True(commands.StatusExited.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Worker_WhenCleanupFails_ShouldDeliverAndRetryMaintenanceAtItsOwnInterval()
    {
        var time = new OutboxTestTimeProvider();
        var commands = new WorkerCommands { FailFirstCleanup = true };
        await using var app = await CreateAsync(time, commands);
        var poll = await time.TakeDelayAsync(PollInterval, Token);
        var cleanup = await time.TakeDelayAsync(CleanupInterval, Token);
        cleanup.Fire();
        cleanup = await time.TakeDelayAsync(CleanupInterval, Token);

        await PublishAsync(app, 1);
        poll.Fire();
        _ = await time.TakeDelayAsync(PollInterval, Token);
        await AssertDeliveredAsync(app, 1);
        Assert.Equal(1, commands.CleanupCount);

        cleanup.Fire();
        _ = await time.TakeDelayAsync(CleanupInterval, Token);
        Assert.Equal(2, commands.CleanupCount);
        Assert.Equal(0, commands.StatusCount);
    }

    [Fact]
    public async Task Worker_WhenProjectionCommits_ShouldWakeBeforeApplicationCallbacksWithoutChangingTheirCount()
    {
        var time = new OutboxTestTimeProvider();
        await using var app = await CreateAsync(time, new WorkerCommands());
        _ = await time.TakeDelayAsync(PollInterval, Token);
        var failure = await Assert.ThrowsAsync<TransactionPostCommitException>(() => app.ExecuteAsync(scope =>
        {
            scope.Resolve<TestRepositoryDbContext>().Add(new GeneratedKeyRow { Title = "generated" });
            scope.Resolve<IUnitOfWorkManager>().Current!.OnCommitted(async () =>
            {
                await time.TakeDelayAsync(PollInterval, Token);
                throw new InvalidOperationException("callback failed after delivery");
            });
            return Task.CompletedTask;
        }, cancellationToken: Token));
        Assert.Equal(1, failure.CallbackNumber);
        Assert.Equal(1, failure.CallbackCount);
        Assert.Equal("callback failed after delivery", failure.InnerException!.Message);
        await AssertDeliveredAsync(app, 1);
    }

    [Fact]
    public async Task Worker_WhenFullBatchPartlyFails_ShouldContinueWithoutWaitingForPoll()
    {
        var time = new OutboxTestTimeProvider();
        var transport = new FailingTransport(failures: 1);
        await using var app = await CreateAsync(time, new WorkerCommands(), transport);
        _ = await time.TakeDelayAsync(PollInterval, Token);
        await PublishAsync(app, 3);
        _ = await time.TakeDelayAsync(PollInterval, Token);
        Assert.Equal(3, transport.Attempts);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
        {
            var rows = await db.Set<OutboxMessage>().OrderBy(row => row.Sequence).ToArrayAsync(ct);
            Assert.NotNull(rows[0].NextAttemptAtUtc);
            Assert.All(rows.Skip(1), row => Assert.NotNull(row.DeliveredAtUtc));
        }, Token);
    }

    [Fact]
    public async Task Worker_WhenFullBatchFails_ShouldObserveCooldownEvenAfterAnotherCommit()
    {
        var time = new OutboxTestTimeProvider();
        var transport = new FailingTransport(failures: 2);
        await using var app = await CreateAsync(time, new WorkerCommands(), transport);
        _ = await time.TakeDelayAsync(PollInterval, Token);
        await PublishAsync(app, 3);
        var cooldown = await time.TakeDelayAsync(PollInterval, Token);
        Assert.Equal(2, transport.Attempts);
        await PublishAsync(app, 1);
        Assert.Equal(2, transport.Attempts);
        cooldown.Fire();
        _ = await time.TakeDelayAsync(PollInterval, Token);
        Assert.Equal(4, transport.Attempts);
    }

    private sealed class FailingTransport(int failures) : IEventTransport
    {
        public int Attempts { get; private set; }

        public Task SendAsync(EventMessage message, CancellationToken cancellationToken)
            => ++Attempts <= failures ? Task.FromException(new IOException("Transport unavailable")) : Task.CompletedTask;
    }

    private static Task<MonicaTestApplication> CreateAsync(OutboxTestTimeProvider time, WorkerCommands commands,
        IEventTransport? transport = null)
        => new RepositoryScenarioFactory(interceptor: commands,
            configure: services =>
            {
                services.AddSingleton<TimeProvider>(time);
                if (transport is null) return;
                services.RemoveAll<IEventTransport>();
                services.AddSingleton(transport);
            },
            configureOutbox: options =>
            {
                options.EnableWorker = true;
                options.BatchSize = 2;
                options.PollInterval = PollInterval;
                options.CleanupInterval = CleanupInterval;
                options.StatusInterval = StatusInterval;
            }).CreateAsync(cancellationToken: Token);

    private static Task PublishAsync(MonicaTestApplication app, int count)
        => app.ExecuteAsync(async scope =>
        {
            for (var i = 0; i < count; i++)
                await scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice($"notice-{i}"), cancellationToken: Token);
        }, cancellationToken: Token);

    private static Task AssertDeliveredAsync(MonicaTestApplication app, int count)
        => app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
        {
            var rows = await db.Set<OutboxMessage>().ToListAsync(ct);
            Assert.Equal(count, rows.Count);
            Assert.All(rows, row =>
            {
                Assert.NotNull(row.DeliveredAtUtc);
                Assert.Equal(1, row.Attempts);
            });
        }, Token);

    private sealed class WorkerCommands : DbCommandInterceptor
    {
        private int _cleanupCount;
        private int _statusCount;
        public int CleanupCount => Volatile.Read(ref _cleanupCount);
        public int StatusCount => Volatile.Read(ref _statusCount);
        public bool BlockStatus { get; init; }
        public bool FailFirstCleanup { get; init; }
        public TaskCompletionSource StatusEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource StatusExited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("COUNT(*)", StringComparison.Ordinal)
                && command.CommandText.Contains("MonicaOutbox", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _statusCount);
                if (BlockStatus)
                {
                    StatusEntered.TrySetResult();
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                    finally { StatusExited.TrySetResult(); }
                }
            }
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.StartsWith("DELETE", StringComparison.Ordinal)
                || !command.CommandText.Contains("MonicaOutbox", StringComparison.Ordinal)) return ValueTask.FromResult(result);
            var count = Interlocked.Increment(ref _cleanupCount);
            if (FailFirstCleanup && count == 1) throw new IOException("Maintenance database unavailable.");
            return ValueTask.FromResult(result);
        }
    }
}
