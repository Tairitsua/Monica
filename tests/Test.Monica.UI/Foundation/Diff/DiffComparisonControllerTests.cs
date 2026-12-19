using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.UI.Diff;
using Monica.UI.Diff.State;
using Xunit;

namespace Test.Monica.UI.Diff;

public sealed class DiffComparisonControllerTests
{
    [Fact]
    public void Input_WhenTextContainsSeparatorsOrSettingsChange_ShouldCompareByField()
    {
        var first = new DiffComparisonInput("a\u001fb", "c", new());
        var second = new DiffComparisonInput("a", "b\u001fc", new());
        first.Should().NotBe(second);
        var changed = first with { Options = first.Options with { IgnoreCase = true } };
        first.Options.IgnoreCase.Should().BeFalse();
        first.Should().NotBe(changed);
    }

    [Fact]
    public async Task RequestAsync_WhenDraftChangesDuringWork_ShouldSerializeAndCompareOnlyLatestPendingDraft()
    {
        var firstResult = NewCompletion<DiffResult>();
        var latestResult = NewCompletion<DiffResult>();
        var latestStarted = NewCompletion();
        var calls = new List<DiffComparisonInput>();
        await using var controller = Controller(input =>
        {
            calls.Add(input);
            if (calls.Count == 1) return firstResult.Task;
            latestStarted.SetResult();
            return latestResult.Task;
        });

        controller.SetDraft(Input("first"));
        var firstWait = controller.RequestAsync();
        controller.SetDraft(Input("superseded"));
        var skippedWait = controller.RequestAsync();
        controller.SetDraft(Input("latest"));
        var latestWait = controller.RequestAsync();
        calls.Select(input => input.NewText).Should().Equal("first");
        controller.State.HasPendingRequest.Should().BeTrue();

        firstResult.SetResult(ComparisonResult("first"));
        await latestStarted.Task;
        calls.Select(input => input.NewText).Should().Equal("first", "latest");
        controller.State.Accepted.Should().BeNull();
        firstWait.IsCompleted.Should().BeFalse();
        skippedWait.IsCompleted.Should().BeFalse();
        latestWait.IsCompleted.Should().BeFalse();

        latestResult.SetResult(ComparisonResult("latest"));
        await Task.WhenAll(firstWait, skippedWait, latestWait);
        controller.State.IsBusy.Should().BeFalse();
        controller.State.IsAcceptedCurrent.Should().BeTrue();
        controller.State.Accepted!.Result.Lines[0].NewContent.Should().Be("latest");
    }

    [Fact]
    public async Task SetDraft_WhenAutomaticWorkIsNotRequested_ShouldRejectOldCompletionAndRetainPriorEvidence()
    {
        var running = NewCompletion<DiffResult>();
        var calls = 0;
        await using var controller = Controller(_ => ++calls == 1
            ? Task.FromResult(ComparisonResult("accepted")) : running.Task);
        controller.SetDraft(Input("accepted"));
        await controller.RequestAsync();
        var accepted = controller.State.Accepted;

        controller.SetDraft(Input("running"));
        var wait = controller.RequestAsync();
        controller.SetDraft(Input("manual draft"));
        running.SetResult(ComparisonResult("running"));
        await wait;

        controller.State.Accepted.Should().BeSameAs(accepted);
        controller.State.IsAcceptedCurrent.Should().BeFalse();
        controller.State.IsBusy.Should().BeFalse();
        calls.Should().Be(2);
        controller.SetDraft(Input("accepted"));
        controller.State.IsAcceptedCurrent.Should().BeTrue();
    }

    [Fact]
    public async Task RequestAsync_WhenCurrentComparisonFails_ShouldKeepWholePriorEvidenceAndIdentifyFailureScope()
    {
        var calls = 0;
        await using var controller = Controller(_ => Task.FromResult<DiffResult>(
            ++calls == 1 ? ComparisonResult("accepted") : DiffResult.TooLarge.Instance));
        controller.SetDraft(Input("accepted"));
        await controller.RequestAsync();
        var accepted = controller.State.Accepted;

        controller.SetDraft(Input("failed"));
        await controller.RequestAsync();
        controller.State.Accepted.Should().BeSameAs(accepted);
        controller.State.IsAcceptedCurrent.Should().BeFalse();
        controller.State.IsFailureCurrent.Should().BeTrue();
        controller.State.Failure!.TooLarge.Should().BeTrue();

        controller.SetDraft(Input("different"));
        controller.State.IsFailureCurrent.Should().BeFalse();
        controller.SetDraft(Input("accepted"));
        controller.State.IsAcceptedCurrent.Should().BeTrue();
    }

    [Fact]
    public async Task RequestAsync_WhenIdenticalRequestIsAlreadyActive_ShouldJoinActualWork()
    {
        var completion = NewCompletion<DiffResult>();
        var calls = 0;
        await using var controller = Controller(_ => { calls++; return completion.Task; });
        controller.SetDraft(Input("same"));
        var first = controller.RequestAsync();
        controller.SetDraft(Input("same")).Should().BeFalse();
        var second = controller.RequestAsync();
        first.Should().BeSameAs(second);
        calls.Should().Be(1);

        completion.SetResult(ComparisonResult("same"));
        await Task.WhenAll(first, second);
        controller.State.IsAcceptedCurrent.Should().BeTrue();
    }

    [Fact]
    public async Task ClearEvidence_WhenWorkIsActive_ShouldDrainWithoutRepopulatingTheSkippedEmptyView()
    {
        var completion = NewCompletion<DiffResult>();
        await using var controller = Controller(_ => completion.Task);
        controller.SetDraft(Input("active"));
        var wait = controller.RequestAsync();
        controller.SetDraft(new DiffComparisonInput("", "", new()));
        controller.ClearEvidence();
        completion.SetResult(ComparisonResult("active"));
        await wait;

        controller.State.Accepted.Should().BeNull();
        controller.State.Failure.Should().BeNull();
        controller.State.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task DisposeAsync_WhenRealWorkIsActive_ShouldStopAdmissionAndAwaitRetirementWithoutAcceptance()
    {
        var completion = NewCompletion<DiffResult>();
        var calls = 0;
        var controller = Controller(_ => { calls++; return completion.Task; });
        controller.SetDraft(Input("active"));
        var wait = controller.RequestAsync();
        controller.SetDraft(Input("queued"));
        var queued = controller.RequestAsync();
        var retirement = controller.DisposeAsync().AsTask();
        retirement.IsCompleted.Should().BeFalse();
        controller.State.IsRetired.Should().BeTrue();
        controller.State.HasPendingRequest.Should().BeFalse();
        controller.SetDraft(Input("retired")).Should().BeFalse();
        await controller.RequestAsync();

        completion.SetResult(ComparisonResult("active"));
        await Task.WhenAll(wait, queued, retirement);
        controller.State.Accepted.Should().BeNull();
        calls.Should().Be(1);
        await controller.DisposeAsync();
    }

    [Fact]
    public async Task RequestAsync_WhenDelegateThrows_ShouldPublishFailureAndAllowAnExplicitRetry()
    {
        var calls = 0;
        await using var controller = Controller(_ => ++calls == 1
            ? throw new InvalidOperationException("delegate failed") : Task.FromResult(ComparisonResult("retried")));
        controller.SetDraft(Input("retried"));
        await controller.RequestAsync();
        controller.State.Failure!.TooLarge.Should().BeFalse();
        controller.State.IsBusy.Should().BeFalse();
        await controller.RequestAsync();
        controller.State.Failure.Should().BeNull();
        controller.State.IsAcceptedCurrent.Should().BeTrue();
    }

    [Fact]
    public async Task SetDraft_WhenReplacingAnActiveComparison_ShouldCancelWorkAndDiscardItsCompletion()
    {
        var started = NewCompletion<CancellationToken>();
        var pending = NewCompletion<DiffResult>();
        await using var controller = new DiffComparisonController((_, token) =>
        {
            started.SetResult(token);
            return pending.Task;
        }, NullLogger.Instance);
        controller.SetDraft(Input("one"));
        var request = controller.RequestAsync();
        var token = await started.Task;
        controller.SetDraft(Input("two"));
        Assert.True(token.IsCancellationRequested);
        pending.SetResult(ComparisonResult("one"));
        await request;
        Assert.Null(controller.State.Accepted);
        Assert.Null(controller.State.Failure);
    }

    [Fact]
    public async Task Accepted_WhenReadByMultipleReaders_ShouldShareTheImmutableComparison()
    {
        var backend = ComparisonResult("source");
        await using var controller = Controller(_ => Task.FromResult(backend));
        controller.SetDraft(Input("source"));
        await controller.RequestAsync();
        Assert.Same(backend, controller.State.Accepted!.Result);
    }

    private static DiffComparisonController Controller(Func<DiffComparisonInput, Task<DiffResult>> compare) =>
        new((input, _) => compare(input), NullLogger.Instance);

    private static DiffComparisonInput Input(string updated) => new("original", updated, new());
    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<T> NewCompletion<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static DiffResult ComparisonResult(string updated) => new DiffHighlightService().Highlight("", updated);
}
