using Monica.Locker.Models;
using Monica.Locker.Providers.InProcess;
using Xunit;

namespace Test.Monica.Locker.Providers.InProcess;

public sealed class InProcessLockProviderTests
{
    [Fact]
    public async Task TryAcquireAsync_WhenSameResourceIsHeld_ShouldExcludeContenderUntilRelease()
    {
        var provider = new InProcessLockProvider();
        var first = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.False(first.HandleLostToken.CanBeCanceled);
        try
        {
            var contender = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
            Assert.Null(contender);
        }
        finally
        {
            await first.DisposeAsync();
        }

        await using var next = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
        Assert.NotNull(next);
    }

    [Fact]
    public async Task TryAcquireAsync_WhenResourcesDiffer_ShouldPermitIndependentOwnership()
    {
        var provider = new InProcessLockProvider();
        await using var first = await provider.TryAcquireAsync("resource-a", Immediate(), TestContext.Current.CancellationToken);
        await using var second = await provider.TryAcquireAsync("resource-b", Immediate(), TestContext.Current.CancellationToken);

        Assert.NotNull(first);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task TryAcquireAsync_WhenWaiterIsCanceled_ShouldNotAcquireAfterOwnerReleases()
    {
        var provider = new InProcessLockProvider();
        var owner = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
        Assert.NotNull(owner);
        try
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var pending = provider.TryAcquireAsync("resource", new LockAcquisitionOptions
            {
                WaitTimeout = Timeout.InfiniteTimeSpan
            }, cancellation.Token);
            Assert.False(pending.IsCompleted);

            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            await owner.DisposeAsync();
        }

        await using var next = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
        Assert.NotNull(next);
    }

    [Fact]
    public async Task TryAcquireAsync_WhenProtectedOperationThrows_ShouldReleaseThroughHandleDisposal()
    {
        var provider = new InProcessLockProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var handle = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
            Assert.NotNull(handle);
            throw new InvalidOperationException("protected operation failed");
        });

        await using var next = await provider.TryAcquireAsync("resource", Immediate(), TestContext.Current.CancellationToken);
        Assert.NotNull(next);
    }

    [Theory]
    [InlineData("resource")]
    [InlineData("different-resource")]
    public async Task DisposeAsync_WhenOldHandleIsDisposedAgain_ShouldNotReleaseReusedEntry(string nextKey)
    {
        var provider = new InProcessLockProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        var first = await provider.TryAcquireAsync("resource", Immediate(), cancellationToken);
        Assert.NotNull(first);
        await first.DisposeAsync();
        Assert.Equal(0, provider.ActiveKeyCount);

        var next = await provider.TryAcquireAsync(nextKey, Immediate(), cancellationToken);
        Assert.NotNull(next);
        await first.DisposeAsync();
        Assert.Null(await provider.TryAcquireAsync(nextKey, Immediate(), cancellationToken));
        await next.DisposeAsync();
        Assert.Equal(0, provider.ActiveKeyCount);

        await using (var final = await provider.TryAcquireAsync(nextKey, Immediate(), cancellationToken))
        {
            Assert.NotNull(final);
        }
        Assert.Equal(0, provider.ActiveKeyCount);
    }

    [Fact]
    public async Task TryAcquireAsync_WhenCancellationRacesRelease_ShouldReleaseExactlyOnce()
    {
        var provider = new InProcessLockProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        for (var i = 0; i < 100; i++)
        {
            var owner = await provider.TryAcquireAsync("resource", Immediate(), cancellationToken);
            Assert.NotNull(owner);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pending = provider.TryAcquireAsync("resource", Infinite(), cancellation.Token);
            Assert.False(pending.IsCompleted);

            await Task.WhenAll(
                Task.Run(async () => await owner.DisposeAsync(), cancellationToken),
                Task.Run(() => cancellation.Cancel(), cancellationToken));
            try
            {
                await using var acquired = await pending;
                Assert.NotNull(acquired);
                Assert.Null(await provider.TryAcquireAsync("resource", Immediate(), cancellationToken));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Assert.True(cancellation.IsCancellationRequested);
            }
            Assert.Equal(0, provider.ActiveKeyCount);

            await using (var next = await provider.TryAcquireAsync("resource", Immediate(), cancellationToken))
            {
                Assert.NotNull(next);
            }
            Assert.Equal(0, provider.ActiveKeyCount);
        }
    }

    [Fact]
    public async Task TryAcquireAsync_WhenWaitersTimeOutAndContend_ShouldExcludePeersAndRetireKey()
    {
        var provider = new InProcessLockProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = await provider.TryAcquireAsync("resource", Immediate(), cancellationToken);
        Assert.NotNull(owner);
        Assert.Null(await provider.TryAcquireAsync("resource",
            new LockAcquisitionOptions { WaitTimeout = TimeSpan.FromMilliseconds(10) }, cancellationToken));
        Assert.Equal(1, provider.ActiveKeyCount);

        var concurrent = 0;
        var maxConcurrent = 0;
        async Task ContendAsync()
        {
            await using var handle = await provider.TryAcquireAsync("resource", Infinite(), cancellationToken);
            Assert.NotNull(handle);
            var count = Interlocked.Increment(ref concurrent);
            try
            {
                Assert.Equal(1, count);
                maxConcurrent = Math.Max(count, maxConcurrent);
                await Task.Yield();
            }
            finally
            {
                Interlocked.Decrement(ref concurrent);
            }
        }
        var waiters = Enumerable.Range(0, 32).Select(_ => ContendAsync()).ToArray();
        Assert.All(waiters, waiter => Assert.False(waiter.IsCompleted));
        await owner.DisposeAsync();
        await Task.WhenAll(waiters);
        Assert.Equal(1, maxConcurrent);
        Assert.Equal(0, provider.ActiveKeyCount);
    }

    private static LockAcquisitionOptions Immediate() => new() { WaitTimeout = TimeSpan.Zero };
    private static LockAcquisitionOptions Infinite() => new() { WaitTimeout = Timeout.InfiniteTimeSpan };
}
