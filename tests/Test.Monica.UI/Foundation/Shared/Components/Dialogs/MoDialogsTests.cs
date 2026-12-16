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
}
