using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.UI.Shared.Components.Dialogs;

public sealed class MoDialogsTests
{
    [Fact]
    public async Task Open_WhenCallerReusesParameters_ShouldKeepIndependentDecisionsAndInputs()
    {
        using var dialogs = new MoDialogs();
        var parameters = new Dictionary<string, object?> { [nameof(MoDialog.Title)] = "First" };
        var first = dialogs.Open<MoDialog>("First", parameters);
        parameters[nameof(MoDialog.Title)] = "Second";
        var second = dialogs.Open<MoDialog>("Second", parameters);

        first.Accept(42);
        first.Cancel();

        Assert.Equal("First", first.Parameters[nameof(MoDialog.Title)]);
        Assert.Equal("Second", second.Parameters[nameof(MoDialog.Title)]);
        Assert.Equal(new MoDialogOutcome(true, 42), await first.Completion);
        Assert.Same(second, Assert.Single(dialogs.Active));
        Assert.False(second.Completion.IsCompleted);
        second.Cancel();
        second.Accept("late");
        Assert.Equal(new MoDialogOutcome(false, null), await second.Completion);
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task ConfirmAsync_WhenCancelled_ShouldNotReturnApproval()
    {
        using var dialogs = new MoDialogs();
        var cancelled = dialogs.ConfirmAsync("Question", "Message", "Apply", "Skip");
        Assert.Single(dialogs.Active).Cancel();
        Assert.False(await cancelled);

        var accepted = dialogs.ConfirmAsync("Question", "Message", "Apply", "Skip", danger: true);
        var active = Assert.Single(dialogs.Active);
        Assert.Equal("Apply", active.Parameters[nameof(MoConfirmation.ConfirmLabel)]);
        Assert.Equal("Skip", active.Parameters[nameof(MoConfirmation.CancelLabel)]);
        Assert.Equal(true, active.Parameters[nameof(MoConfirmation.Danger)]);
        active.Accept();
        Assert.True(await accepted);
    }

    [Fact]
    public async Task Retire_WhenNavigating_ShouldCancelOnlyParticipatingDialogsThenSealTheScopeOnDisposal()
    {
        var dialogs = new MoDialogs();
        var busy = dialogs.Open<MoDialog>("Blocked", options: new() { Dismissible = false });
        var persistent = dialogs.Open<MoSideSheet>("Details", options: new() { CloseOnNavigation = false });
        var confirmation = dialogs.OpenConfirmation("Question", "Message", "Apply", "Skip");

        dialogs.Retire(navigation: true);

        Assert.False((await busy.Completion).Accepted);
        Assert.False((await confirmation.Completion).Accepted);
        Assert.False(persistent.Completion.IsCompleted);
        Assert.Same(persistent, Assert.Single(dialogs.Active));

        dialogs.Dispose();
        Assert.False((await persistent.Completion).Accepted);
        Assert.Empty(dialogs.Active);
        Assert.Throws<ObjectDisposedException>(() => dialogs.Open<MoDialog>("Late"));
    }

    [Fact]
    public async Task Retirement_WhenCancelledBeforeRender_ShouldCompleteAndRejectLateRegistration()
    {
        using var dialogs = new MoDialogs();
        var session = dialogs.Open<MoDialog>("Before render");
        var retirement = session.Retirement;
        Assert.False(retirement.IsCompleted);

        session.Cancel();

        Assert.True(retirement.IsCompletedSuccessfully);
        Assert.False(session.TryRegisterRetirement(() => throw new InvalidOperationException("Too late")));
        Assert.False((await session.Completion).Accepted);
    }

    [Fact]
    public async Task Retirement_WhenCleanupIsPending_ShouldPublishDecisionAndDrainEachOwnerOnce()
    {
        using var dialogs = new MoDialogs();
        var session = dialogs.Open<MoDialog>("Editor");
        var confirm = dialogs.Open<MoDialog>("Confirmation");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Assert.True(session.TryRegisterRetirement(() =>
        {
            ++calls;
            confirm.Cancel();
            return release.Task;
        }));
        Assert.False(session.TryRegisterRetirement(() => throw new InvalidOperationException("Duplicate")));

        session.Accept("saved");
        session.Cancel();

        Assert.Equal("saved", (await session.Completion).Value);
        Assert.False((await confirm.Completion).Accepted);
        Assert.False(session.Retirement.IsCompleted);
        release.SetResult();
        await session.Retirement;
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Retirement_WhenOneCallbackFails_ShouldPreserveDecisionsAndRetireOtherSessions()
    {
        using var dialogs = new MoDialogs();
        var first = dialogs.Open<MoDialog>("First");
        var second = dialogs.Open<MoDialog>("Second");
        var failure = new InvalidOperationException("Cleanup failed");
        Assert.True(second.TryRegisterRetirement(() => throw failure));

        dialogs.Retire(navigation: true);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => second.Retirement));
        Assert.False((await second.Completion).Accepted);
        Assert.False((await first.Completion).Accepted);
        Assert.True(first.Retirement.IsCompletedSuccessfully);
        Assert.Empty(dialogs.Active);
    }
}
