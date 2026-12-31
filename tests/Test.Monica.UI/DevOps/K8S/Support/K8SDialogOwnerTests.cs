using Monica.DevOps.UI;
using Monica.DevOps.UI.K8S.Dialogs;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.DevOps.K8S.Support;

public sealed class K8SDialogOwnerTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ShowAsync_WhenOpeningReentersRetirement_ShouldCancelTheUnpublishedSession()
    {
        using var dialogs = new MoDialogs();
        var owner = new DevOpsDialogOwner(dialogs);
        MoDialogSession? opening = null;
        Task? retirement = null;
        dialogs.Changed += RetireOnOpen;

        var showing = owner.ShowAsync<K8SOperationReviewDialog>("Detail", new());
        dialogs.Changed -= RetireOnOpen;

        Assert.NotNull(opening);
        Assert.NotNull(retirement);
        await retirement.WaitAsync(Deadline, TestContext.Current.CancellationToken);
        Assert.Same(retirement, owner.DisposeAsync().AsTask());
        Assert.Null(await showing);
        Assert.False((await opening.Completion).Accepted);
        Assert.False(opening.TryRegisterRetirement(() => Task.CompletedTask));
        Assert.Null(await owner.ShowAsync<K8SOperationReviewDialog>("Retired", new()));
        Assert.Empty(dialogs.Active);

        void RetireOnOpen()
        {
            if (opening is not null) return;
            opening = Assert.Single(dialogs.Active);
            retirement = owner.DisposeAsync().AsTask();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShowAsync_WhenDecisionIsFinal_ShouldWaitForCleanupAndIgnoreSubsequentDecisions(bool accept)
    {
        using var dialogs = new MoDialogs();
        await using var owner = new DevOpsDialogOwner(dialogs);
        var showing = owner.ShowAsync<K8SOperationReviewDialog>("Review", new());
        var decision = Assert.Single(dialogs.Active);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(decision.TryRegisterRetirement(() => cleanup.Task));
        try
        {
            if (accept) decision.Accept(true);
            else decision.Cancel();
            decision.Accept(true);
            decision.Cancel();
            Assert.Equal(accept, (await decision.Completion).Accepted);
            Assert.False(showing.IsCompleted);
            Assert.Null(await owner.ShowAsync<K8SOperationReviewDialog>("Overlap", new()));
            Assert.Empty(dialogs.Active);
        }
        finally { cleanup.TrySetResult(); }

        var result = await showing.WaitAsync(Deadline, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(accept, result.Accepted);
        Assert.Equal(accept, result.Value is true);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("navigation")]
    [InlineData("scope")]
    public async Task DisposeAsync_WhenAnotherDialogIsNested_ShouldJoinTheNestedProducer(string reason)
    {
        using var dialogs = new MoDialogs();
        var owner = new DevOpsDialogOwner(dialogs);
        var nested = new DevOpsDialogOwner(dialogs);
        var inspecting = owner.ShowAsync<K8SOperationReviewDialog>("Detail", new());
        var parent = Assert.Single(dialogs.Active);
        Assert.True(parent.TryRegisterRetirement(() => nested.DisposeAsync().AsTask()));
        var reading = nested.ShowAsync<K8SOperationReviewDialog>("Review", new());
        var review = dialogs.Active.Last();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(review.TryRegisterRetirement(() => cleanup.Task));

        Task retirement;
        try
        {
            if (reason == "scope") dialogs.Dispose();
            if (reason == "navigation") dialogs.Retire(navigation: true);
            retirement = owner.DisposeAsync().AsTask();
            Assert.Empty(dialogs.Active);
            Assert.False((await parent.Completion).Accepted);
            Assert.False((await review.Completion).Accepted);
            Assert.False(inspecting.IsCompleted);
            Assert.False(reading.IsCompleted);
            Assert.False(retirement.IsCompleted);
            Assert.Same(retirement, owner.DisposeAsync().AsTask());
            Assert.Null(await nested.ShowAsync<K8SOperationReviewDialog>("Late", new()));
        }
        finally { cleanup.TrySetResult(); }

        await retirement.WaitAsync(Deadline, TestContext.Current.CancellationToken);
        Assert.Null(await reading);
        Assert.Null(await inspecting);
    }

    [Fact]
    public async Task DisposeAsync_WhenReviewCleanupFails_ShouldObserveFailureOnceEvenWithoutAnOutlet()
    {
        using var dialogs = new MoDialogs();
        var owner = new DevOpsDialogOwner(dialogs);
        var inspecting = owner.ShowAsync<K8SOperationReviewDialog>("Review", new());
        var review = Assert.Single(dialogs.Active);
        var calls = 0;
        var failure = new InvalidOperationException("Review cleanup failed");
        Assert.True(review.TryRegisterRetirement(() =>
        {
            calls++;
            throw failure;
        }));

        var retirement = owner.DisposeAsync().AsTask();
        review.Cancel();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            retirement.WaitAsync(Deadline, TestContext.Current.CancellationToken)));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => inspecting));
        Assert.Equal(1, calls);
        Assert.Empty(dialogs.Active);
    }
}
