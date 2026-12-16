using Monica.AI.UI.Shared.Components;
using Monica.AI.UI.Shared.Support;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.AI.UI.Shared.Support;

public sealed class AIAdministrationDialogSessionTests
{
    [Fact]
    public async Task DisposeAsync_WhenEditorIsUnrendered_ShouldCancelOnlyItsOwnSession()
    {
        using var dialogs = new MoDialogs();
        var other = dialogs.Open<MoDialog>("Independent");
        var owner = new AIAdministrationDialogSession(dialogs);
        var show = owner.ShowAsync<AIAdministrationConfirmation>("Owned", new());

        await owner.DisposeAsync();
        await owner.DisposeAsync();

        Assert.False((await show)!.Accepted);
        Assert.Same(other, Assert.Single(dialogs.Active));
        Assert.False(other.Completion.IsCompleted);
        Assert.Null(await owner.ShowAsync<AIAdministrationConfirmation>("Retired", new()));
    }

    [Fact]
    public async Task DisposeAsync_WhenWorkOutlivesCancellation_ShouldAwaitTheRegisteredTask()
    {
        using var dialogs = new MoDialogs();
        var owner = new AIAdministrationDialogSession(dialogs);
        var show = owner.ShowAsync<AIAdministrationConfirmation>("Editor", new());
        var session = Assert.Single(dialogs.Active);
        var release = NewGate();
        var started = NewGate();
        var calls = 0;
        Assert.True(session.TryRegisterRetirement(() =>
        {
            ++calls;
            started.SetResult();
            return release.Task;
        }));

        var retirement = owner.DisposeAsync().AsTask();
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False((await session.Completion).Accepted);
        Assert.False(show.IsCompleted);
        Assert.False(retirement.IsCompleted);
        Assert.Same(retirement, owner.DisposeAsync().AsTask());
        release.SetResult();
        await Task.WhenAll(retirement, show);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task DisposeAsync_WhenAnAcceptedEditorIsStillDraining_ShouldPreserveTheOriginalDecision()
    {
        using var dialogs = new MoDialogs();
        var owner = new AIAdministrationDialogSession(dialogs);
        var show = owner.ShowAsync<AIAdministrationConfirmation>("Editor", new());
        var session = Assert.Single(dialogs.Active);
        var release = NewGate();
        Assert.True(session.TryRegisterRetirement(() => release.Task));

        session.Accept("saved");
        var retirement = owner.DisposeAsync().AsTask();

        Assert.False(show.IsCompleted);
        Assert.False(retirement.IsCompleted);
        release.SetResult();
        Assert.Equal("saved", (await show)!.Value);
        await retirement;
    }

    [Fact]
    public async Task DisposeAsync_WhenARegisteredOperationFails_ShouldObserveTheOriginalFailure()
    {
        using var dialogs = new MoDialogs();
        var owner = new AIAdministrationDialogSession(dialogs);
        var show = owner.ShowAsync<AIAdministrationConfirmation>("Editor", new());
        var session = Assert.Single(dialogs.Active);
        var release = NewGate();
        var failure = new InvalidOperationException("Cleanup failed");
        Assert.True(session.TryRegisterRetirement(() => release.Task));

        var retirement = owner.DisposeAsync().AsTask();
        await session.Completion;
        release.SetException(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => show));
        var observed = await Assert.ThrowsAsync<AggregateException>(() => retirement);
        Assert.Same(failure, Assert.Single(observed.Flatten().InnerExceptions));
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task ShowAsync_WhenOneEditorIsPending_ShouldRejectReentryUntilCleanupCompletes()
    {
        using var dialogs = new MoDialogs();
        await using var owner = new AIAdministrationDialogSession(dialogs);
        var pending = owner.ShowAsync<AIAdministrationConfirmation>("First", new());
        var first = Assert.Single(dialogs.Active);
        var release = NewGate();
        Assert.True(first.TryRegisterRetirement(() => release.Task));

        Assert.Null(await owner.ShowAsync<AIAdministrationConfirmation>("Duplicate", new()));
        first.Accept(true);
        Assert.Null(await owner.ShowAsync<AIAdministrationConfirmation>("Before cleanup", new()));
        release.SetResult();
        Assert.True((await pending)!.Accepted);

        var next = owner.ShowAsync<AIAdministrationConfirmation>("Second", new());
        Assert.Single(dialogs.Active).Cancel();
        Assert.False((await next)!.Accepted);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, null, false)]
    [InlineData(false, true, false)]
    public async Task ConfirmAsync_WhenDecisionArrives_ShouldRequireExplicitApproval(bool accept, bool? value, bool expected)
    {
        using var dialogs = new MoDialogs();
        await using var owner = new AIAdministrationDialogSession(dialogs);
        var confirmation = owner.ConfirmAsync("Title", "Question", "Confirm", compact: true);
        var session = Assert.Single(dialogs.Active);

        if (accept) session.Accept(value);
        else session.Cancel();

        Assert.Equal(expected, await confirmation);
    }

    [Fact]
    public async Task WaitAsync_WhenAChatOperationIsCancelled_ShouldCancelItsOwnPendingDecision()
    {
        using var dialogs = new MoDialogs();
        using var cancellation = new CancellationTokenSource();
        var session = dialogs.Open<MoDialog>("Approval");
        var waiting = AIAdministrationDialogSession.WaitAsync(session, cancellation.Token);

        await cancellation.CancelAsync();

        Assert.False((await waiting).Accepted);
        Assert.Empty(dialogs.Active);
    }

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
