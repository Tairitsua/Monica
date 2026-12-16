using Monica.JobScheduler.Models;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class SchedulerDialogSessionTests
{
    [Fact]
    public async Task OpenAsync_WhenNativeResultCompletes_ShouldPassExactFrozenRequestAndActualResultOnce()
    {
        var request = new PolicyRequest(new JobId(" 运营/华东?revision=%25 ", " 作业/#导出?x=1 "), "revision-1");
        using var dialogs = new MoDialogs();
        PolicyRequest? produced = null;
        PolicyRequest? accepted = null;
        MoDialogOutcome? acceptedResult = null;
        var callbacks = 0;
        await using var session = new SchedulerDialogSession<PolicyRequest>(target =>
        {
            produced = target;
            return Open(dialogs);
        }, (target, result) =>
        {
            accepted = target;
            acceptedResult = result;
            callbacks++;
            return Task.CompletedTask;
        });

        var operation = session.OpenAsync(request);
        await ObserveAsync(session.OpenAsync(request with { Revision = "revision-2" }));
        var dialog = Assert.Single(dialogs.Active);
        dialog.Accept("persisted-policy");
        dialog.Cancel();
        await ObserveAsync(operation);

        Assert.Same(request, produced);
        Assert.Same(request, accepted);
        Assert.Same(await dialog.Completion, acceptedResult);
        Assert.Equal(new MoDialogOutcome(true, "persisted-policy"), acceptedResult);
        Assert.Equal(1, callbacks);
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task DisposeAsync_WhenOpeningReentersRetirement_ShouldCancelLateSessionWithoutCallback()
    {
        using var dialogs = new MoDialogs();
        SchedulerDialogSession<int>? session = null;
        Task? retirement = null;
        MoDialogSession? late = null;
        var callbacks = 0;
        session = new SchedulerDialogSession<int>(_ =>
        {
            retirement = session!.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            return late = Open(dialogs);
        }, (_, _) =>
        {
            callbacks++;
            return Task.CompletedTask;
        });

        await ObserveAsync(session.OpenAsync(42));
        Assert.Same(retirement, session.DisposeAsync().AsTask());
        await ObserveAsync(retirement!);
        Assert.False((await late!.Completion).Accepted);
        await ObserveAsync(session.OpenAsync(99));
        Assert.Empty(dialogs.Active);
        Assert.Equal(0, callbacks);
    }

    [Fact]
    public async Task DisposeAsync_WhenCompletionCallbackIsAlreadyRunning_ShouldDrainItAndRejectDuplicateAdmission()
    {
        using var dialogs = new MoDialogs();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producers = 0;
        var session = new SchedulerDialogSession<string>(_ =>
        {
            producers++;
            return Open(dialogs);
        }, async (_, _) =>
        {
            entered.TrySetResult();
            await ObserveAsync(release.Task);
        });
        try
        {
            var operation = session.OpenAsync("exact target");
            Assert.Single(dialogs.Active).Cancel();
            await ObserveAsync(entered.Task);
            var retirement = session.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            await ObserveAsync(session.OpenAsync("another target"));
            Assert.Equal(1, producers);
            release.TrySetResult();
            await ObserveAsync(Task.WhenAll(operation, retirement));
        }
        finally
        {
            release.TrySetResult();
            await ObserveAsync(session.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task DisposeAsync_WhenLateCancellationNotificationFails_ShouldKeepTheResultAndObserveTheFailure()
    {
        using var dialogs = new MoDialogs();
        var failure = new IOException("The outlet failed after cancellation.");
        void Fail() => throw failure;
        MoDialogSession? late = null;
        SchedulerDialogSession<int>? session = null;
        Task? retirement = null;
        session = new SchedulerDialogSession<int>(_ =>
        {
            retirement = session!.DisposeAsync().AsTask();
            late = Open(dialogs);
            dialogs.Changed += Fail;
            return late;
        }, (_, _) => throw new InvalidOperationException("Cancellation must not deliver a decision."));

        try
        {
            await Assert.ThrowsAsync<IOException>(() => ObserveAsync(session.OpenAsync(42)));
            Assert.False((await late!.Completion).Accepted);
            var error = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement!));
            Assert.Same(failure, Assert.Single(error.InnerExceptions));
            Assert.Same(retirement, session.DisposeAsync().AsTask());
        }
        finally
        {
            dialogs.Changed -= Fail;
        }
    }

    [Fact]
    public async Task OpenAsync_ShouldDrainRegisteredWorkBeforeReleasingAdmissionOrRefreshing()
    {
        using var dialogs = new MoDialogs();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbacks = 0;
        await using var session = new SchedulerDialogSession<int>(_ => Open(dialogs), (_, _) =>
        {
            callbacks++;
            return Task.CompletedTask;
        });
        var operation = session.OpenAsync(1);
        var dialog = Assert.Single(dialogs.Active);
        Assert.True(dialog.TryRegisterRetirement(() => release.Task));

        try
        {
            dialog.Accept();
            await ObserveAsync(dialog.Completion);
            Assert.False(operation.IsCompleted);
            await ObserveAsync(session.OpenAsync(2));
            Assert.Empty(dialogs.Active);
            Assert.Equal(0, callbacks);
        }
        finally
        {
            release.SetResult();
        }

        await ObserveAsync(operation);
        Assert.Equal(1, callbacks);
    }

    [Fact]
    public async Task DisposeAsync_ShouldDrainDialogRetirementAndSurfaceItsFailureWithoutRefreshing()
    {
        using var dialogs = new MoDialogs();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SchedulerDialogSession<int>(_ => Open(dialogs),
            (_, _) => throw new InvalidOperationException("A retired route cannot refresh."));
        var operation = session.OpenAsync(1);
        var dialog = Assert.Single(dialogs.Active);
        Assert.True(dialog.TryRegisterRetirement(() => cleanup.Task));

        var retirement = session.DisposeAsync().AsTask();
        Assert.False((await dialog.Completion).Accepted);
        Assert.False(retirement.IsCompleted);
        var error = new IOException("Cleanup failed.");
        cleanup.SetException(error);

        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => ObserveAsync(operation)));
        var failure = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        Assert.Same(error, Assert.Single(failure.InnerExceptions));
    }

    private sealed record PolicyRequest(JobId JobId, string Revision);
    private static MoDialogSession Open(MoDialogs dialogs) =>
        dialogs.OpenConfirmation("Title", "Message", "Accept", "Cancel");
    private static Task ObserveAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
