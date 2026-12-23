using Monica.JobScheduler.Services.Support;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models.Execution;
using Monica.Testing.Time;
using NSubstitute;
using Xunit;

namespace Test.Monica.JobScheduler.Services;

public sealed partial class JobExecutionWorkerHostedServiceTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("operator")]
    [InlineData("timeout")]
    [InlineData("shutdown")]
    public async Task Cancellation_RenewsUntilThePhysicalAttemptReturns(string cause)
    {
        var token = TestContext.Current.CancellationToken;
        using var stop = new CancellationTokenSource();
        var time = new ControllableTimeProvider(NOW);
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationIgnoringRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationIgnoringRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var renewals = 0;
        var twice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns(call =>
            {
                if (Interlocked.Increment(ref renewals) == 2) twice.TrySetResult();
                return CreateActiveRenewal() with
                {
                    Status = cause == "operator" ? JobLeaseRenewalStatus.CancellationRequested : JobLeaseRenewalStatus.Active
                };
            });
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            null, timeProvider: time);
        var lease = CreateLease(definition.Declaration.JobKey, TimeSpan.FromSeconds(cause == "timeout" ? 5 : 120));
        var task = worker.ExecuteLeaseAsync(lease, stop.Token);
        try
        {
            await probe.Started.Task.WaitAsync(Budget, token);
            if (cause == "shutdown") await stop.CancelAsync();
            var first = cause == "timeout" ? 5 : 15;
            if (cause == "shutdown") await probe.Cancelled.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(first));
            await probe.Cancelled.Task.WaitAsync(Budget, token);
            await time.WaitForTimerAsync(TimeSpan.FromSeconds(first + 15), token);
            time.Advance(TimeSpan.FromSeconds(15));
            await twice.Task.WaitAsync(Budget, token);
            Assert.True(renewals >= 2);
            Assert.False(task.IsCompleted);
            await store.DidNotReceive().CompleteAttemptAsync(Arg.Any<JobAttemptCompletion>(), Arg.Any<CancellationToken>());
            await store.DidNotReceive().ReleaseLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<CancellationToken>());
        }
        finally { probe.Release.TrySetResult(); }
        await task.WaitAsync(Budget, token);
        var expected = cause == "operator" ? JobAttemptOutcome.Cancelled :
            cause == "timeout" ? JobAttemptOutcome.Failed : JobAttemptOutcome.Succeeded;
        await store.Received(1).CompleteAttemptAsync(Arg.Is<JobAttemptCompletion>(x => x.Outcome == expected), Arg.Any<CancellationToken>());
        if (cause == "timeout")
            await store.Received().RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>(), true);
    }

    [Fact]
    public async Task Shutdown_CooperativeAttemptReleasesItsLeaseAfterCleanup()
    {
        var token = TestContext.Current.CancellationToken;
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationObservingRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationObservingRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(), null);
        using var stop = new CancellationTokenSource();
        var task = worker.ExecuteLeaseAsync(CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(1)), stop.Token);
        await probe.Started.Task.WaitAsync(Budget, token);
        await stop.CancelAsync();
        await task.WaitAsync(Budget, token);
        Assert.True(probe.Exited.Task.IsCompleted);
        await store.Received(1).ReleaseLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TimeoutDuringRenewal_ShouldPersistEvidenceImmediatelyAfterThePendingGrant()
    {
        var token = TestContext.Current.CancellationToken;
        var time = new ControllableTimeProvider(NOW);
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationIgnoringRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationIgnoringRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<JobLeaseRenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns(call =>
            {
                if (!call.Arg<bool>())
                {
                    entered.TrySetResult();
                    return pending.Task;
                }
                observed.TrySetResult();
                return Task.FromResult(CreateActiveRenewal());
            });
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            null, timeProvider: time);
        var task = worker.ExecuteLeaseAsync(CreateLease(definition.Declaration.JobKey, TimeSpan.FromSeconds(16)), token);
        try
        {
            await probe.Started.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(15));
            await entered.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(1));
            await probe.Cancelled.Task.WaitAsync(Budget, token);
            Assert.False(observed.Task.IsCompleted);
            pending.SetResult(CreateActiveRenewal());
            // A crash before the next regular heartbeat must not turn an observed timeout into a normal loss.
            await observed.Task.WaitAsync(Budget, token);
        }
        finally
        {
            pending.TrySetResult(CreateActiveRenewal());
            probe.Release.TrySetResult();
            await task.WaitAsync(Budget, token);
        }
        await store.Received(1).RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>(), true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlockedRenewal_CannotOverlapOrReviveExpiredOwnership(bool finishBeforeLoss)
    {
        var token = TestContext.Current.CancellationToken;
        var time = new ControllableTimeProvider(NOW);
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationIgnoringRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationIgnoringRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<JobLeaseRenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(_ => { entered.TrySetResult(); return pending.Task; });
        store.CompleteAttemptAsync(Arg.Any<JobAttemptCompletion>(), Arg.Any<CancellationToken>())
            .Returns(_ => { settled.TrySetResult(); return new JobAttemptCompletionResult { Status = JobAttemptCompletionStatus.Applied }; });
        var runtime = new JobSchedulerRuntimeState();
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            null, runtime, time);
        var task = worker.ExecuteLeaseAsync(CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(2)), token);
        try
        {
            await probe.Started.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(15));
            await entered.Task.WaitAsync(Budget, token);
            if (finishBeforeLoss)
            {
                probe.Release.TrySetResult();
                await settled.Task.WaitAsync(Budget, token);
            }
            else
            {
                time.AdvanceAfterPause(TimeSpan.FromSeconds(44));
                await probe.Cancelled.Task.WaitAsync(Budget, token);
            }
            Assert.False(task.IsCompleted);
            await store.Received(1).RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        }
        finally
        {
            pending.TrySetResult(CreateActiveRenewal());
            probe.Release.TrySetResult();
        }
        await task.WaitAsync(Budget, token);
        Assert.Equal(finishBeforeLoss, settled.Task.IsCompleted);
        Assert.Equal(0, runtime.BlockedSlots);
    }

    [Fact]
    public async Task Renewal_WhenProviderCancellationOutlivesItsTask_ShouldKeepTheSlotUntilBothExit()
    {
        var token = TestContext.Current.CancellationToken;
        var time = new ControllableTimeProvider(NOW);
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationIgnoringRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationIgnoringRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<JobLeaseRenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<CancellationToken>().Register(() =>
                {
                    pending.TrySetResult(CreateActiveRenewal());
                    cancelling.TrySetResult();
                    release.Wait(Budget, token);
                });
                entered.TrySetResult();
                return pending.Task;
            });
        store.CompleteAttemptAsync(Arg.Any<JobAttemptCompletion>(), Arg.Any<CancellationToken>())
            .Returns(_ => { settled.TrySetResult(); return new JobAttemptCompletionResult { Status = JobAttemptCompletionStatus.Applied }; });
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(), null, timeProvider: time);
        var task = worker.ExecuteLeaseAsync(CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(2)), token);
        try
        {
            await probe.Started.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(15));
            await entered.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(5));
            await cancelling.Task.WaitAsync(Budget, token);
            probe.Release.TrySetResult();
            await settled.Task.WaitAsync(Budget, token);
            Assert.False(task.IsCompleted);
            await store.Received(1).RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        }
        finally
        {
            release.Set();
            probe.Release.TrySetResult();
        }
        await task.WaitAsync(Budget, token);
    }

    [Fact]
    public async Task BlockedCancellationCallback_KeepsSlotAndRenewalUntilCallbackExits()
    {
        var token = TestContext.Current.CancellationToken;
        using var stop = new CancellationTokenSource();
        var time = new ControllableTimeProvider(NOW);
        var probe = new BlockingCancellationProbe();
        using var host = CreateJobHost<BlockingCancellationRecurringJob, BlockingCancellationProbe>(probe);
        var definition = CreateDefinition<BlockingCancellationRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        store.RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(CreateActiveRenewal());
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            null, timeProvider: time);
        var task = worker.ExecuteLeaseAsync(CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(1)), stop.Token);
        try
        {
            await probe.Started.Task.WaitAsync(Budget, token);
            await stop.CancelAsync();
            await probe.CallbackEntered.Task.WaitAsync(Budget, token);
            time.Advance(TimeSpan.FromSeconds(15));
            await time.WaitForTimerAsync(TimeSpan.FromSeconds(30), token);
            Assert.False(task.IsCompleted);
            await store.Received().RenewLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        }
        finally { probe.ReleaseCallback.TrySetResult(); }
        await task.WaitAsync(Budget, token);
        Assert.True(probe.CallbackExited.Task.IsCompleted);
    }

    [Fact]
    public async Task Finalization_WhenSettlementIsUncertain_ShouldKeepOnlyItsOwnSlotAndNeverReplayTheWrite()
    {
        var token = TestContext.Current.CancellationToken;
        var time = new ControllableTimeProvider(NOW);
        var probe = new CompletionProbe();
        using var host = CreateJobHost<CompletingRecurringJob, CompletionProbe>(probe);
        var definition = CreateDefinition<CompletingRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource<JobAttemptCompletionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.CompleteAttemptAsync(Arg.Any<JobAttemptCompletion>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (call.Arg<JobAttemptCompletion>().LeaseKey.InstanceId == "other")
                    return Task.FromResult(new JobAttemptCompletionResult { Status = JobAttemptCompletionStatus.Applied });
                call.Arg<CancellationToken>().Register(() => cancelled.TrySetResult());
                started.TrySetResult();
                return first.Task;
            });
        var runtime = new JobSchedulerRuntimeState();
        var (worker, options) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            null, runtime, time);
        var lease = CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(2));
        probe.Completion.SetResult();
        var task = worker.ExecuteLeaseAsync(lease, token);
        try
        {
            await started.Task.WaitAsync(Budget, token);
            time.Advance(options.Value.ExecutionFinalizationTimeout);
            await cancelled.Task.WaitAsync(Budget, token);
            Assert.Equal(1, runtime.BlockedSlots);
            var other = lease with
            {
                Execution = lease.Execution with { InstanceId = "other" },
                LeaseKey = lease.LeaseKey with { InstanceId = "other" }
            };
            await worker.ExecuteLeaseAsync(other, token).WaitAsync(Budget, token);
            Assert.False(task.IsCompleted);
        }
        finally { first.TrySetException(new TimeoutException("Commit result unknown.")); }
        await task.WaitAsync(Budget, token);
        Assert.Equal(0, runtime.BlockedSlots);
        await store.Received(1).CompleteAttemptAsync(
            Arg.Is<JobAttemptCompletion>(completion => completion.LeaseKey.InstanceId == lease.Execution.InstanceId), Arg.Any<CancellationToken>());
        await store.DidNotReceive().ReleaseLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PausedClaimCannotDispatchAfterItsConfirmedDeadline()
    {
        var token = TestContext.Current.CancellationToken;
        var time = new ControllableTimeProvider(NOW);
        var probe = new CompletionProbe();
        using var host = CreateJobHost<CompletingRecurringJob, CompletionProbe>(probe);
        var definition = CreateDefinition<CompletingRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            null, timeProvider: time);
        var start = time.GetTimestamp();
        time.AdvanceAfterPause(TimeSpan.FromMinutes(2));
        await worker.ExecuteLeaseAsync(CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(3)), token, start)
            .WaitAsync(Budget, token);
        Assert.False(probe.Started.Task.IsCompleted);
        await store.Received(1).ReleaseLeaseAsync(Arg.Any<JobLeaseKey>(), Arg.Any<CancellationToken>());
    }
}
