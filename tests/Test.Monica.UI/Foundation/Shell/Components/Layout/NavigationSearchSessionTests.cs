using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Monica.UI.Shell.Components.Layout;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.UI.Shell.Components.Layout;

public sealed class NavigationSearchSessionTests
{
    [Fact]
    public async Task RequestAsync_WhenDialogIsOpen_ShouldAcknowledgeOnceAndDrainBeforeNavigation()
    {
        using var dialogs = new MoDialogs();
        var retiring = NewCompletion();
        var release = NewCompletion();
        var navigated = new TaskCompletionSource<NavigationSearchEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        var opened = 0;
        await using var session = new NavigationSearchSession(() =>
        {
            opened++;
            return dialogs.Open<TestPage>("Search");
        }, DispatchImmediately, entry => navigated.SetResult(entry));

        await session.RequestAsync().WaitAsync(token);
        var search = Assert.Single(dialogs.Active);
        Assert.True(search.TryRegisterRetirement(() =>
        {
            retiring.SetResult();
            return release.Task;
        }));
        await session.RequestAsync().WaitAsync(token);
        var target = Entry("/job-scheduler?filter=x");
        search.Accept(target);
        await retiring.Task.WaitAsync(token);
        var repeated = session.RequestAsync();
        Assert.False(navigated.Task.IsCompleted);
        release.SetResult();
        await repeated.WaitAsync(token);
        Assert.Same(target, await navigated.Task.WaitAsync(token));
        Assert.Equal(1, opened);
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task RequestAsync_WhenHostSwitchesToBuiltInSearch_ShouldOpenAndCancelEvenBeforeRender()
    {
        using var dialogs = new MoDialogs();
        var calls = 0;
        var session = new NavigationSearchSession(
            () => dialogs.Open<TestPage>("Search"), DispatchImmediately, _ => Assert.Fail("Canceled search navigated."));
        await session.RequestAsync(() => { calls++; return Task.CompletedTask; });
        await session.RequestAsync();
        var search = Assert.Single(dialogs.Active);
        await session.DisposeAsync();
        Assert.Equal(1, calls);
        Assert.False((await search.Completion).Accepted);
        Assert.True(search.Retirement.IsCompletedSuccessfully);
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task DisposeAsync_WhenOpeningReentersRetirement_ShouldCancelTheLateSession()
    {
        using var dialogs = new MoDialogs();
        Task? retirement = null;
        NavigationSearchSession? session = null;
        MoDialogSession? search = null;
        session = new NavigationSearchSession(() =>
        {
            retirement = session!.DisposeAsync().AsTask();
            return search = dialogs.Open<TestPage>("Search");
        }, DispatchImmediately, _ => Assert.Fail("Retired launcher navigated."));
        await session.RequestAsync();
        await retirement!.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False((await search!.Completion).Accepted);
        Assert.Empty(dialogs.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_WhenChildCleanupReentersLauncher_ShouldShareDrainAndObserveFailure(bool fail)
    {
        using var dialogs = new MoDialogs();
        var release = NewCompletion();
        var session = new NavigationSearchSession(
            () => dialogs.Open<TestPage>("Search"), DispatchImmediately, _ => Assert.Fail("Retired launcher navigated."));
        await session.RequestAsync();
        var search = Assert.Single(dialogs.Active);
        Task? nested = null;
        Assert.True(search.TryRegisterRetirement(() =>
        {
            nested = session.DisposeAsync().AsTask();
            return release.Task;
        }));
        var disposal = session.DisposeAsync().AsTask();
        Assert.Same(nested, disposal);
        Assert.False(disposal.IsCompleted);
        var token = TestContext.Current.CancellationToken;
        if (fail)
        {
            var failure = new InvalidOperationException("Cleanup failed");
            release.SetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => disposal.WaitAsync(token)));
        }
        else
        {
            release.SetResult();
            await disposal.WaitAsync(token);
        }
    }

    [Fact]
    public async Task RequestAsync_WhenRetirementWinsQueuedNavigation_ShouldSuppressItAndDrainTheDispatch()
    {
        using var dialogs = new MoDialogs();
        var reserved = NewCompletion();
        var release = NewCompletion();
        var session = new NavigationSearchSession(
            () => dialogs.Open<TestPage>("Search"), async action =>
            {
                reserved.SetResult();
                await release.Task;
                action();
            }, _ => Assert.Fail("Retired launcher navigated."));
        await session.RequestAsync();
        Assert.Single(dialogs.Active).Accept(Entry("/private"));
        await reserved.Task.WaitAsync(TestContext.Current.CancellationToken);
        var disposal = session.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);
        release.SetResult();
        await disposal.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RequestAsync_WhenNavigationReentersRetirement_ShouldCompleteItsAlreadyAdmittedChain()
    {
        using var dialogs = new MoDialogs();
        var navigated = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        NavigationSearchSession? session = null;
        session = new NavigationSearchSession(
            () => dialogs.Open<TestPage>("Search"), DispatchImmediately,
            _ => navigated.SetResult(session!.DisposeAsync().AsTask()));
        await session.RequestAsync();
        Assert.Single(dialogs.Active).Accept(Entry("/ready"));
        await navigated.Task.Unwrap().WaitAsync(TestContext.Current.CancellationToken);
        Assert.Same(await navigated.Task, session.DisposeAsync().AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestAsync_WhenOpeningOrChildFails_ShouldRetainFailureAcrossReopening(bool opening)
    {
        using var dialogs = new MoDialogs();
        var failure = new InvalidOperationException("Search failed");
        var count = 0;
        var session = new NavigationSearchSession(() =>
        {
            if (++count == 1 && opening) throw failure;
            return dialogs.Open<TestPage>("Search");
        }, DispatchImmediately, _ => Assert.Fail("Canceled search navigated."));
        if (opening)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => session.RequestAsync()));
        }
        else
        {
            await session.RequestAsync();
            var first = Assert.Single(dialogs.Active);
            Assert.True(first.TryRegisterRetirement(() => Task.FromException(failure)));
            first.Cancel();
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        while (count < 2)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            await session.RequestAsync();
        }
        Assert.Single(dialogs.Active).Cancel();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => session.DisposeAsync().AsTask().WaitAsync(token)));
    }

    [Fact]
    public async Task DisposeAsync_WhenCustomCallbackIsPending_ShouldCoalesceAndDrainItsActualTaskWithoutOpeningNativeDialog()
    {
        var callback = NewCompletion();
        var customCalls = 0;
        var shown = 0;
        var session = new NavigationSearchSession(() =>
        {
            shown++;
            throw new InvalidOperationException("The host callback owns this request.");
        }, DispatchImmediately, _ => { });
        Task CustomSearch()
        {
            customCalls++;
            return callback.Task;
        }

        var first = session.RequestAsync(CustomSearch);
        var repeated = session.RequestAsync(CustomSearch);
        var disposal = session.DisposeAsync().AsTask();
        var retiredRequest = session.RequestAsync(CustomSearch);

        first.Should().BeSameAs(repeated);
        first.IsCompleted.Should().BeFalse();
        disposal.IsCompleted.Should().BeFalse();
        retiredRequest.IsCompletedSuccessfully.Should().BeTrue();
        callback.SetResult();
        await Task.WhenAll(first, disposal).WaitAsync(TestContext.Current.CancellationToken);

        customCalls.Should().Be(1);
        shown.Should().Be(0);
        session.DisposeAsync().AsTask().Should().BeSameAs(disposal);
    }

    [Fact]
    public async Task DisposeAsync_WhenCustomCallbackIsCanceled_ShouldPreserveItsCancellation()
    {
        var callback = NewCompletion();
        var cancellation = new CancellationToken(canceled: true);
        var session = new NavigationSearchSession(
            () => throw new InvalidOperationException("The host callback owns this request."),
            DispatchImmediately, _ => { });
        var request = session.RequestAsync(() => callback.Task);
        var disposal = session.DisposeAsync().AsTask();

        callback.SetCanceled(cancellation);
        var requestCancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => request.WaitAsync(TestContext.Current.CancellationToken));
        var disposalCancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => disposal.WaitAsync(TestContext.Current.CancellationToken));

        request.IsCanceled.Should().BeTrue();
        disposal.IsCanceled.Should().BeTrue();
        requestCancellation.CancellationToken.Should().Be(cancellation);
        disposalCancellation.CancellationToken.Should().Be(cancellation);
    }

    private static Task DispatchImmediately(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private static NavigationSearchEntry Entry(string route)
    {
        var page = new PageDefinition(route, typeof(TestPage), UIRegistryText.Literal(route), requiredPermission: null);
        var item = new NavigationItem(page, icon: null, categoryId: BuiltInNavigationCategoryIds.Uncategorized, order: 0);
        return new NavigationSearchEntry(item, route, string.Empty, string.Empty, string.Empty, Icon: null);
    }

    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class TestPage : ComponentBase;
}
