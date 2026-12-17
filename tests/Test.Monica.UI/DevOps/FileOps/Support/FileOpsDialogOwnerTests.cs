using Monica.DevOps.UI;
using Monica.DevOps.UI.FileOps.Dialogs;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.DevOps.FileOps.Support;

public sealed class FileOpsDialogOwnerTests
{
    [Fact]
    public async Task DisposeAsync_WhenDialogHasNotRendered_ShouldCancelItAndRejectFurtherAdmission()
    {
        using var dialogs = new MoDialogs();
        var owner = new DevOpsDialogOwner(dialogs);
        var showing = owner.ShowAsync<FileOpsCreateDirectoryDialog>("Create", new());
        var session = Assert.Single(dialogs.Active);

        Assert.Null(await owner.ShowAsync<FileOpsCreateDirectoryDialog>("Concurrent", new()));
        await owner.DisposeAsync();
        session.Accept("late");

        Assert.Null(await showing);
        Assert.False((await session.Completion).Accepted);
        Assert.False(session.TryRegisterRetirement(() => Task.CompletedTask));
        Assert.Null(await owner.ShowAsync<FileOpsCreateDirectoryDialog>("Retired", new()));
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task DisposeAsync_WhenDecisionPrecedesCleanup_ShouldJoinTheCleanupAndRejectAdoption()
    {
        using var dialogs = new MoDialogs();
        var owner = new DevOpsDialogOwner(dialogs);
        var showing = owner.ShowAsync<FileOpsBatchDeleteConfirmDialog>("Delete", new());
        var session = Assert.Single(dialogs.Active);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(session.TryRegisterRetirement(() => cleanup.Task));
        session.Accept(true);
        var retirement = owner.DisposeAsync().AsTask();
        try
        {
            Assert.True((await session.Completion).Accepted);
            Assert.False(showing.IsCompleted);
            Assert.False(retirement.IsCompleted);
            Assert.Same(retirement, owner.DisposeAsync().AsTask());
        }
        finally { cleanup.TrySetResult(); }

        await retirement.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Null(await showing);
    }

    [Fact]
    public async Task DisposeAsync_WhenCleanupFails_ShouldReportTheFailureAndRunItOnce()
    {
        using var dialogs = new MoDialogs();
        var owner = new DevOpsDialogOwner(dialogs);
        var showing = owner.ShowAsync<FileOpsBatchDeleteConfirmDialog>("Delete", new());
        var session = Assert.Single(dialogs.Active);
        var attempts = 0;
        var failure = new InvalidOperationException("Cleanup failed.");
        Assert.True(session.TryRegisterRetirement(() =>
        {
            attempts++;
            return Task.FromException(failure);
        }));

        var retirement = owner.DisposeAsync().AsTask();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => retirement));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => showing));
        Assert.Same(retirement, owner.DisposeAsync().AsTask());
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task ShowAsync_WhenUserCancels_ShouldAllowAnotherIndependentDecision()
    {
        using var dialogs = new MoDialogs();
        await using var owner = new DevOpsDialogOwner(dialogs);
        var first = owner.ShowAsync<FileOpsCreateDirectoryDialog>("Create", new());
        var cancelled = Assert.Single(dialogs.Active);
        cancelled.Cancel();
        Assert.Equal(new MoDialogOutcome(false, null), await first);

        var next = owner.ShowAsync<FileOpsCreateDirectoryDialog>("Create again", new());
        cancelled.Accept("stale");
        Assert.False(next.IsCompleted);
        Assert.Single(dialogs.Active).Accept("folder");
        Assert.Equal(new MoDialogOutcome(true, "folder"), await next);
    }
}
