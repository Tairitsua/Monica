using Monica.Configuration.UI.Support;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationDialogSessionLifetimeTests
{
    [Fact]
    public async Task DisposeAsync_WithoutOutlet_ClosesTheSessionAndRejectsLateRegistration()
    {
        using var dialogs = new MoDialogs();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var opening = session.OpenAsync();
        var dialog = Assert.Single(dialogs.Active);
        var retirement = session.DisposeAsync().AsTask();

        await ObserveAsync(retirement);
        Assert.False((await ObserveAsync(opening))!.Accepted);
        Assert.False(dialog.TryRegisterRetirement(() => Task.CompletedTask));
        Assert.Same(retirement, session.DisposeAsync().AsTask());
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task DisposeAsync_WhenDecisionCompletesInsideOpen_JoinsRegisteredWork()
    {
        using var dialogs = new MoDialogs();
        var release = Signal();
        var session = new ConfigurationDialogSession(() =>
        {
            var dialog = Open(dialogs);
            Assert.True(dialog.TryRegisterRetirement(() => release.Task));
            dialog.Cancel();
            return dialog;
        });
        var opening = session.OpenAsync();
        var retirement = session.DisposeAsync().AsTask();
        Assert.Empty(dialogs.Active);
        Assert.False(opening.IsCompleted);
        Assert.False(retirement.IsCompleted);

        release.SetResult();
        Assert.False((await ObserveAsync(opening))!.Accepted);
        await ObserveAsync(retirement);
    }

    [Fact]
    public async Task DisposeAsync_WhenDecisionPrecedesCleanupFailure_ReportsFailureToBothWaiters()
    {
        using var dialogs = new MoDialogs();
        var release = Signal();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var opening = session.OpenAsync();
        var dialog = Assert.Single(dialogs.Active);
        Assert.True(dialog.TryRegisterRetirement(() => release.Task));
        dialog.Accept();
        var retirement = session.DisposeAsync().AsTask();
        Assert.False(retirement.IsCompleted);

        var failure = new InvalidOperationException("reconciliation");
        release.SetException(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => ObserveAsync(opening)));
        var retired = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        Assert.Contains(failure, retired.InnerExceptions);
    }

    [Fact]
    public async Task OpenAsync_WhenAnotherDialogReplacesTheFirst_DrainsOnlyItsOwnRegistration()
    {
        using var dialogs = new MoDialogs();
        var release = Signal();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var opening = session.OpenAsync();
        var original = Assert.Single(dialogs.Active);
        Assert.True(original.TryRegisterRetirement(() => release.Task));
        Assert.False(original.TryRegisterRetirement(() => Task.CompletedTask));
        original.Cancel();
        var replacement = Open(dialogs);
        var retirement = session.DisposeAsync().AsTask();

        Assert.False(opening.IsCompleted);
        Assert.False(retirement.IsCompleted);
        release.SetResult();
        Assert.Same(await ObserveAsync(original.Completion), await ObserveAsync(opening));
        await ObserveAsync(retirement);
        Assert.Same(replacement, Assert.Single(dialogs.Active));
    }

    [Fact]
    public async Task DisposeAsync_WhenOwnerCancelsDuringOpen_ClosesAndDrainsTheLateSession()
    {
        using var dialogs = new MoDialogs();
        using var cancellation = new CancellationTokenSource();
        var release = Signal();
        var session = new ConfigurationDialogSession(() =>
        {
            var dialog = Open(dialogs);
            Assert.True(dialog.TryRegisterRetirement(() => release.Task));
            cancellation.Cancel();
            return dialog;
        }, cancellation.Token);
        var opening = session.OpenAsync();
        var retirement = session.DisposeAsync().AsTask();

        Assert.Empty(dialogs.Active);
        Assert.False(opening.IsCompleted);
        Assert.False(retirement.IsCompleted);
        release.SetResult();
        Assert.False((await ObserveAsync(opening))!.Accepted);
        await ObserveAsync(retirement);
    }

    [Fact]
    public async Task DisposeAsync_WhenAlreadyApplied_RetainsDecisionUntilReconciliationDrains()
    {
        using var dialogs = new MoDialogs();
        using var cancellation = new CancellationTokenSource();
        var release = Signal();
        var session = new ConfigurationDialogSession(() => Open(dialogs), cancellation.Token);
        var opening = session.OpenAsync();
        var dialog = Assert.Single(dialogs.Active);
        Assert.True(dialog.TryRegisterRetirement(() => release.Task));

        dialog.Accept("persisted");
        await cancellation.CancelAsync();
        var retirement = session.DisposeAsync().AsTask();
        Assert.False(opening.IsCompleted);
        Assert.False(retirement.IsCompleted);
        release.SetResult();
        var result = await ObserveAsync(opening);
        Assert.True(result!.Accepted);
        Assert.Equal("persisted", result.Value);
        await ObserveAsync(retirement);
    }

    [Fact]
    public async Task DisposeAsync_WhenParentOwnsNestedInspector_ClosesChildBeforeJoiningItsRead()
    {
        using var dialogs = new MoDialogs();
        var parent = new ConfigurationDialogSession(() => Open(dialogs));
        var parentOpening = parent.OpenAsync();
        var owner = Assert.Single(dialogs.Active);
        var child = new ConfigurationDialogSession(() => Open(dialogs));
        var childOpening = child.OpenAsync();
        var reader = dialogs.Active.Last();
        var release = Signal();
        Assert.True(reader.TryRegisterRetirement(() => release.Task));
        Assert.True(owner.TryRegisterRetirement(() => child.DisposeAsync().AsTask()));

        var retirement = parent.DisposeAsync().AsTask();
        Assert.Empty(dialogs.Active);
        Assert.False(parentOpening.IsCompleted);
        Assert.False(childOpening.IsCompleted);
        Assert.False(retirement.IsCompleted);

        release.SetResult();
        await ObserveAsync(retirement);
        Assert.False((await ObserveAsync(childOpening))!.Accepted);
        Assert.False((await ObserveAsync(parentOpening))!.Accepted);
    }

    [Fact]
    public async Task DisposeAsync_WhenCloseAndCleanupFail_ObservesBothFailures()
    {
        using var dialogs = new MoDialogs();
        var release = Signal();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var opening = session.OpenAsync();
        var dialog = Assert.Single(dialogs.Active);
        Assert.True(dialog.TryRegisterRetirement(() => release.Task));
        static void Fail() => throw new InvalidOperationException("close");
        dialogs.Changed += Fail;
        var retirement = session.DisposeAsync().AsTask();
        dialogs.Changed -= Fail;
        Assert.True(dialog.Completion.IsCompleted);
        Assert.False(retirement.IsCompleted);

        release.SetException(new ApplicationException("cleanup"));
        var openFailure = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(opening));
        var retirementFailure = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        Assert.Contains(openFailure.InnerExceptions, e => e.Message == "close");
        Assert.Contains(openFailure.InnerExceptions, e => e.Message == "cleanup");
        Assert.Contains(openFailure, retirementFailure.InnerExceptions);
    }

    private static MoDialogSession Open(MoDialogs dialogs) => dialogs.OpenConfirmation("Review", "Apply?", "Apply", "Cancel");
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task ObserveAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private static Task<T> ObserveAsync<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
