using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Monica.Markdown.UI.UIMarkdown.State;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.Markdown.UIMarkdown.State;

public sealed class MarkdownViewerDialogSessionTests
{
    [Fact]
    public async Task ShowAsync_DuringPreparation_ShouldIgnoreRepeatAndPreventOpeningAfterRetirement()
    {
        using var dialogs = new MoDialogs();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preparations = 0;
        var owner = new MarkdownViewerDialogSession(dialogs, () =>
        {
            Interlocked.Increment(ref preparations);
            start.TrySetResult();
            return resume.Task;
        });
        var openings = 0;
        dialogs.Changed += () => Interlocked.Increment(ref openings);

        var first = owner.ShowAsync<TestDialog>("Search", new Dictionary<string, object?>());
        await start.Task.WaitAsync(TestContext.Current.CancellationToken);
        (await owner.ShowAsync<TestDialog>("Repeat", new Dictionary<string, object?>())).Should().BeNull();
        var retirement = owner.DisposeAsync().AsTask();
        retirement.IsCompleted.Should().BeFalse();
        resume.SetResult();
        await retirement;

        (await first).Should().BeNull();
        preparations.Should().Be(1);
        openings.Should().Be(0);
    }

    [Fact]
    public async Task DisposeAsync_ShouldCancelOnlyTheOwnedDialogAndDrainRegisteredWorkOnce()
    {
        using var dialogs = new MoDialogs();
        var unrelated = dialogs.Open<TestDialog>("Other");
        var owner = new MarkdownViewerDialogSession(dialogs, static () => Task.CompletedTask);
        var (show, session) = await OpenAsync(dialogs, owner);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        session.TryRegisterRetirement(() =>
        {
            Interlocked.Increment(ref calls);
            return cleanup.Task;
        }).Should().BeTrue();

        var first = owner.DisposeAsync().AsTask();
        var second = owner.DisposeAsync().AsTask();
        var decision = await session.Completion.WaitAsync(TestContext.Current.CancellationToken);

        decision.Accepted.Should().BeFalse();
        first.IsCompleted.Should().BeFalse();
        second.IsCompleted.Should().BeFalse();
        show.IsCompleted.Should().BeFalse();
        cleanup.SetResult();
        await Task.WhenAll(first, second, show);
        (await show).Should().BeSameAs(decision);
        calls.Should().Be(1);
        (await owner.ShowAsync<TestDialog>("Late", new Dictionary<string, object?>())).Should().BeNull();
        dialogs.Active.Should().Equal(unrelated);
    }

    [Fact]
    public async Task ShowAsync_WhenDecisionPrecedesCleanup_ShouldBlockReopeningAndDrainTokenlessWork()
    {
        using var dialogs = new MoDialogs();
        var owner = new MarkdownViewerDialogSession(dialogs, static () => Task.CompletedTask);
        var (show, session) = await OpenAsync(dialogs, owner);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.TryRegisterRetirement(() => cleanup.Task).Should().BeTrue();

        session.Accept("docs");
        show.IsCompleted.Should().BeFalse();
        (await owner.ShowAsync<TestDialog>("Duplicate", new Dictionary<string, object?>())).Should().BeNull();
        var retirement = owner.DisposeAsync().AsTask();
        retirement.IsCompleted.Should().BeFalse();
        cleanup.SetResult();
        await Task.WhenAll(show, retirement);
        (await show)!.Value.Should().Be("docs");
    }

    [Fact]
    public async Task DisposeAsync_WhenRegisteredCleanupFails_ShouldReleaseDecisionAndPropagateRetirementFailure()
    {
        using var dialogs = new MoDialogs();
        var owner = new MarkdownViewerDialogSession(dialogs, static () => Task.CompletedTask);
        var (show, session) = await OpenAsync(dialogs, owner);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.TryRegisterRetirement(() => cleanup.Task).Should().BeTrue();

        var first = owner.DisposeAsync().AsTask();
        var second = owner.DisposeAsync().AsTask();
        (await session.Completion.WaitAsync(TestContext.Current.CancellationToken)).Accepted.Should().BeFalse();
        cleanup.SetException(new InvalidOperationException("Cleanup failed."));

        await ((Func<Task>)(() => show)).Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => first)).Should().ThrowAsync<AggregateException>();
        await ((Func<Task>)(() => second)).Should().ThrowAsync<AggregateException>();
        dialogs.Active.Should().BeEmpty();
    }

    private static async Task<(Task<MoDialogOutcome?> Show, MoDialogSession Session)> OpenAsync(
        MoDialogs dialogs, MarkdownViewerDialogSession owner)
    {
        var opened = new TaskCompletionSource<MoDialogSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnOpen() => opened.TrySetResult(dialogs.Active[^1]);
        dialogs.Changed += OnOpen;
        try
        {
            var show = owner.ShowAsync<TestDialog>("Search", new Dictionary<string, object?>());
            return (show, await opened.Task.WaitAsync(TestContext.Current.CancellationToken));
        }
        finally { dialogs.Changed -= OnOpen; }
    }

    private sealed class TestDialog : ComponentBase;
}
