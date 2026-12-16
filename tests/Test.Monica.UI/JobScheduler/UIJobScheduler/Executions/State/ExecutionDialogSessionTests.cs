using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.State;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.JobScheduler.UI.UIJobScheduler.Executions.State;

public sealed class ExecutionDialogSessionTests
{
    private static readonly TimeSpan ObservationTimeout = TimeSpan.FromSeconds(10);
    private const string InstanceId = "owner:上海/job?revision=2026#execution%25";

    [Fact]
    public async Task OpenAsync_WhenNativeResultCompletes_ShouldRefreshOnceWithExactIdentity()
    {
        using var dialogs = new MoDialogs();
        string? openedIdentity = null;
        var refreshCalls = 0;
        await using var session = new ExecutionDialogSession(identity =>
        {
            openedIdentity = identity;
            return Open(dialogs);
        }, () =>
        {
            refreshCalls++;
            return Task.CompletedTask;
        });

        var operation = session.OpenAsync(InstanceId);
        Assert.Equal(InstanceId, openedIdentity);
        Assert.False(operation.IsCompleted);
        Assert.Equal(0, refreshCalls);
        var dialog = Assert.Single(dialogs.Active);
        dialog.Accept(true);
        dialog.Cancel();
        await ObserveAsync(operation);

        Assert.Equal(1, refreshCalls);
        Assert.True((await dialog.Completion).Accepted);
    }

    [Fact]
    public async Task DisposeAsync_WhenOpeningIsPending_ShouldRejectDuplicatesAndDrainLateNativeResult()
    {
        using var dialogs = new MoDialogs();
        using var release = new ManualResetEventSlim();
        var started = NewSignal();
        var openCalls = 0;
        MoDialogSession? late = null;
        var session = new ExecutionDialogSession(identity =>
        {
            openCalls++;
            Assert.Equal(InstanceId, identity);
            started.TrySetResult();
            if (!release.Wait(ObservationTimeout, TestContext.Current.CancellationToken)) throw new TimeoutException();
            return late = Open(dialogs);
        }, () => throw new InvalidOperationException("A retired owner cannot refresh."));

        var operation = Task.Run(() => session.OpenAsync(InstanceId), TestContext.Current.CancellationToken);
        try
        {
            await ObserveAsync(started.Task);
            await ObserveAsync(session.OpenAsync("duplicate"));
            var retirement = session.DisposeAsync().AsTask();
            Assert.Same(retirement, session.DisposeAsync().AsTask());
            Assert.False(retirement.IsCompleted);
            await ObserveAsync(session.OpenAsync("retired/execution"));
            release.Set();
            await ObserveAsync(Task.WhenAll(operation, retirement));
            Assert.Equal(1, openCalls);
            Assert.False((await late!.Completion).Accepted);
            Assert.Empty(dialogs.Active);
        }
        finally
        {
            release.Set();
            await ObserveAsync(session.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task DisposeAsync_WhenAnotherSessionIsActive_ShouldLeaveItsNativeOwnershipIndependent()
    {
        using var dialogs = new MoDialogs();
        var secondRefreshes = 0;
        var first = new ExecutionDialogSession(_ => Open(dialogs),
            () => throw new InvalidOperationException("The retired inspector cannot refresh."));
        await using var second = new ExecutionDialogSession(_ => Open(dialogs), () =>
        {
            secondRefreshes++;
            return Task.CompletedTask;
        });

        var firstOperation = first.OpenAsync("first/execution");
        var firstDialog = Assert.Single(dialogs.Active);
        var secondOperation = second.OpenAsync("second/execution");
        await ObserveAsync(Task.WhenAll(firstOperation, first.DisposeAsync().AsTask()));
        Assert.False((await firstDialog.Completion).Accepted);
        Assert.False(secondOperation.IsCompleted);
        Assert.Single(dialogs.Active).Accept(true);
        await ObserveAsync(secondOperation);
        Assert.Equal(1, secondRefreshes);
    }

    [Fact]
    public async Task DisposeAsync_WhenCloseReentersRetirement_ShouldReuseTheReservedCompletion()
    {
        using var dialogs = new MoDialogs();
        Task? reenteredRetirement = null;
        var session = new ExecutionDialogSession(_ => Open(dialogs),
            () => throw new InvalidOperationException("The retired inspector cannot refresh."));
        var operation = session.OpenAsync(InstanceId);
        void Reenter() => reenteredRetirement = session.DisposeAsync().AsTask();
        dialogs.Changed += Reenter;
        var retirement = session.DisposeAsync().AsTask();
        dialogs.Changed -= Reenter;

        Assert.Same(retirement, reenteredRetirement);
        Assert.Same(retirement, session.DisposeAsync().AsTask());
        await ObserveAsync(Task.WhenAll(operation, retirement));
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task DisposeAsync_WhenCancellationNotificationFails_ShouldJoinTheResultAndReportTheFailure()
    {
        using var dialogs = new MoDialogs();
        var failure = new InvalidOperationException("The outlet failed after cancellation.");
        var session = new ExecutionDialogSession(_ => Open(dialogs),
            () => throw new InvalidOperationException("The retired inspector cannot refresh."));
        var operation = session.OpenAsync(InstanceId);
        var dialog = Assert.Single(dialogs.Active);
        void Fail() => throw failure;
        dialogs.Changed += Fail;
        var retirement = session.DisposeAsync().AsTask();
        dialogs.Changed -= Fail;

        var actual = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        Assert.Same(failure, Assert.Single(actual.InnerExceptions));
        Assert.Same(retirement, session.DisposeAsync().AsTask());
        Assert.False((await dialog.Completion).Accepted);
        await ObserveAsync(operation);
    }

    [Fact]
    public async Task DisposeAsync_WhenRefreshWasAlreadyAdmitted_ShouldDrainItAndRejectNewInspectors()
    {
        using var dialogs = new MoDialogs();
        var entered = NewSignal();
        var release = NewSignal();
        var refreshCalls = 0;
        var session = new ExecutionDialogSession(_ => Open(dialogs), async () =>
        {
            refreshCalls++;
            entered.TrySetResult();
            await ObserveAsync(release.Task);
        });
        try
        {
            var operation = session.OpenAsync(InstanceId);
            Assert.Single(dialogs.Active).Cancel();
            await ObserveAsync(entered.Task);
            var retirement = session.DisposeAsync().AsTask();
            Assert.False(operation.IsCompleted);
            Assert.False(retirement.IsCompleted);
            await ObserveAsync(session.OpenAsync("retired/execution"));
            Assert.Empty(dialogs.Active);
            release.TrySetResult();
            await ObserveAsync(Task.WhenAll(operation, retirement));
            Assert.Equal(1, refreshCalls);
        }
        finally
        {
            release.TrySetResult();
            await ObserveAsync(session.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task OpenAsync_WhenExternalCallbacksCoordinateWithAnotherThread_ShouldNotHoldAdmissionGate()
    {
        using var dialogs = new MoDialogs();
        ExecutionDialogSession? session = null;
        var readers = new List<Task>();
        var refreshes = 0;
        void AttemptReentry()
        {
            using var signal = new ManualResetEventSlim();
            readers.Add(Task.Run(async () =>
            {
                try { await ObserveAsync(session!.OpenAsync("reentrant/execution")); }
                finally { signal.Set(); }
            }, TestContext.Current.CancellationToken));
            if (!signal.Wait(ObservationTimeout, TestContext.Current.CancellationToken))
                throw new TimeoutException("An external callback could not coordinate with another admission.");
        }

        session = new ExecutionDialogSession(_ =>
        {
            AttemptReentry();
            return Open(dialogs);
        }, () =>
        {
            AttemptReentry();
            refreshes++;
            return Task.CompletedTask;
        });

        var first = session.OpenAsync(InstanceId);
        Assert.Single(dialogs.Active).Accept(true);
        await ObserveAsync(first);
        var second = session.OpenAsync("second/execution");
        dialogs.Changed += AttemptReentry;
        var retirement = session.DisposeAsync().AsTask();
        dialogs.Changed -= AttemptReentry;
        await ObserveAsync(Task.WhenAll(second, retirement));
        Assert.Equal(1, refreshes);
        Assert.Equal(4, readers.Count);
        await ObserveAsync(Task.WhenAll(readers));
    }

    private static MoDialogSession Open(MoDialogs dialogs) => dialogs.Open<ExecutionDetailDialog>("Execution");
    private static Task ObserveAsync(Task task) => task.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
