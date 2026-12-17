using AwesomeAssertions;
using Monica.UI.Hosting;
using Xunit;

namespace Test.Monica.UI.Foundation.Hosting;

public sealed class OperationLifetimeTests
{
    private static readonly TimeSpan ObservationTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task RetireAsync_WhenProducerIgnoresCancellation_ShouldCancelDrainAndRunCleanupOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var release = Signal<int>();
        var cancellationObserved = Signal<bool>();
        using var registration = lifetime.Token.Register(() => cancellationObserved.TrySetResult(true));
        var cleanupCalls = 0;

        var operation = lifetime.RunAsync(_ => release.Task, ct);
        var retirement = lifetime.RetireAsync(() =>
        {
            cleanupCalls++;
            return ValueTask.CompletedTask;
        }).AsTask();

        await ObserveAsync(cancellationObserved.Task);
        Assert.Same(retirement, lifetime.RetireAsync().AsTask());
        lifetime.Token.IsCancellationRequested.Should().BeTrue();
        lifetime.IsRetired.Should().BeTrue();
        retirement.IsCompleted.Should().BeFalse();
        cleanupCalls.Should().Be(0);

        release.SetResult(42);
        (await ObserveAsync(operation)).Should().Be(42);
        await ObserveAsync(retirement);
        cleanupCalls.Should().Be(1);

        var invoked = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(lifetime.RunAsync(_ =>
        {
            invoked = true;
            return Task.CompletedTask;
        }, ct)));
        invoked.Should().BeFalse();
        lifetime.TryApply(() => throw new InvalidOperationException("Retired state updated.")).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_WhenSynchronousPrefixStartsRetirement_ShouldDrainReservedOperation()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var release = Signal<int>();
        Task? retirement = null;
        var cleanupCalls = 0;
        var producerCalls = 0;

        var operation = lifetime.RunAsync(_ =>
        {
            producerCalls++;
            retirement = lifetime.RetireAsync(() => cleanupCalls++).AsTask();
            return release.Task;
        }, ct);

        retirement.Should().NotBeNull();
        lifetime.IsRetired.Should().BeTrue();
        retirement!.IsCompleted.Should().BeFalse();
        cleanupCalls.Should().Be(0);
        lifetime.TryApply(() => throw new InvalidOperationException("Retired state updated.")).Should().BeFalse();

        release.SetResult(17);
        (await ObserveAsync(operation)).Should().Be(17);
        await ObserveAsync(retirement);
        producerCalls.Should().Be(1);
        cleanupCalls.Should().Be(1);
        Assert.Same(retirement, lifetime.RetireAsync(() => cleanupCalls++).AsTask());
    }

    [Fact]
    public async Task RetireAsync_WhenCalledRepeatedlyWithAsyncCleanup_ShouldShareDrainAndRunFirstCleanupOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var release = Signal<int>();
        var cleanupStarted = Signal<bool>();
        var cleanupRelease = Signal<bool>();
        var cleanupCount = 0;
        var secondCleanupCount = 0;

        var operation = lifetime.RunAsync(_ => release.Task, ct);
        var first = lifetime.RetireAsync(async () =>
        {
            cleanupCount++;
            cleanupStarted.TrySetResult(true);
            await ObserveAsync(cleanupRelease.Task);
        }).AsTask();
        var second = lifetime.RetireAsync(() =>
        {
            secondCleanupCount++;
            return ValueTask.CompletedTask;
        }).AsTask();

        second.Should().BeSameAs(first);
        release.SetResult(1);
        await ObserveAsync(operation);
        await ObserveAsync(cleanupStarted.Task);
        first.IsCompleted.Should().BeFalse();
        cleanupRelease.SetResult(true);

        await ObserveAsync(Task.WhenAll(first, second));
        await lifetime.DisposeAsync();
        cleanupCount.Should().Be(1);
        secondCleanupCount.Should().Be(0);
    }

    [Fact]
    public async Task ExactOwnerCancellation_ShouldCancelOperationWithoutFailingRetirement()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var proceed = Signal<bool>();
        var canceled = Signal<bool>();
        var operation = lifetime.RunAsync(async token =>
        {
            using var registration = token.Register(() => canceled.TrySetResult(true));
            await proceed.Task;
            token.ThrowIfCancellationRequested();
        }, ct);

        var retirement = lifetime.RetireAsync().AsTask();
        await ObserveAsync(canceled.Task);
        proceed.SetResult(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(operation));
        operation.IsCanceled.Should().BeTrue();
        await ObserveAsync(retirement);
    }

    [Fact]
    public async Task ExplicitCallerCancellation_ShouldCancelOperationWithoutFailingRetirement()
    {
        var lifetime = new OperationLifetime();
        using var caller = new CancellationTokenSource();
        var started = Signal<bool>();
        var operation = lifetime.RunAsync(async token =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 1;
        }, caller.Token);

        await ObserveAsync(started.Task);
        await caller.CancelAsync();

        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(operation));
        canceled.CancellationToken.Should().Be(caller.Token);
        operation.IsCanceled.Should().BeTrue();
        lifetime.IsRetired.Should().BeFalse();
        await lifetime.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignCancellation_ShouldRemainAFaultEvenDuringRetirement(bool useForeignToken)
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var proceed = Signal<bool>();
        using var foreign = new CancellationTokenSource();
        await foreign.CancelAsync();

        var operation = lifetime.RunAsync(async _ =>
        {
            await proceed.Task;
            throw new OperationCanceledException(useForeignToken ? foreign.Token : default);
        }, ct);

        var retirement = lifetime.RetireAsync().AsTask();
        proceed.SetResult(true);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(operation));
        operation.IsFaulted.Should().BeTrue();
        operation.IsCanceled.Should().BeFalse();
        var retired = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        retired.InnerExceptions.Should().Contain(failure);
    }

    [Fact]
    public async Task RetireAsync_WhenCancellationProducerAndCleanupFail_ShouldReportAllFailuresAndCleanOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var release = Signal<int>();
        var cancellationFailure = new IOException("Cancellation callback failed.");
        var producerFailure = new ApplicationException("Tokenless producer failed.");
        var cleanupFailure = new InvalidOperationException("Cleanup failed.");
        Task? nestedRetirement = null;
        var cleanupCount = 0;
        using var registration = lifetime.Token.Register(() =>
        {
            nestedRetirement = lifetime.RetireAsync().AsTask();
            throw cancellationFailure;
        });

        var operation = lifetime.RunAsync(_ => release.Task, ct);
        var retirement = lifetime.RetireAsync(() =>
        {
            cleanupCount++;
            return ValueTask.FromException(cleanupFailure);
        }).AsTask();
        release.SetException(producerFailure);

        (await Assert.ThrowsAsync<ApplicationException>(() => ObserveAsync(operation))).Should().BeSameAs(producerFailure);
        var failure = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        var flattened = failure.Flatten().InnerExceptions;
        flattened.Should().HaveCount(3);
        flattened.Should().Contain(cancellationFailure);
        flattened.Should().Contain(producerFailure);
        flattened.Should().Contain(cleanupFailure);
        nestedRetirement.Should().BeSameAs(retirement);
        (await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(lifetime.RetireAsync().AsTask()))).Should().BeSameAs(failure);
        cleanupCount.Should().Be(1);
    }

    [Fact]
    public async Task RetireAsync_WhenWorkWaitsOnSerialization_ShouldDrainAllReservationsBeforeCleanup()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        using var gate = new SemaphoreSlim(1, 1);
        var release = Signal<bool>();
        var entered = Signal<bool>();
        var firstCanceled = Signal<bool>();
        var producers = 0;

        async Task<int> ProduceAsync(CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                producers++;
                using var registration = token.Register(() => firstCanceled.TrySetResult(true));
                entered.TrySetResult(true);
                await ObserveAsync(release.Task);
                token.ThrowIfCancellationRequested();
                return 1;
            }
            finally { gate.Release(); }
        }

        var first = lifetime.RunAsync(ProduceAsync, ct);
        await ObserveAsync(entered.Task);
        var second = lifetime.RunAsync(ProduceAsync, ct);
        var cleanupCalled = false;
        var retirement = lifetime.RetireAsync(() => cleanupCalled = true).AsTask();

        await ObserveAsync(firstCanceled.Task);
        retirement.IsCompleted.Should().BeFalse();
        cleanupCalled.Should().BeFalse();
        release.TrySetResult(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(first));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(second));
        await ObserveAsync(retirement);
        cleanupCalled.Should().BeTrue();
        producers.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_WhenExternalProducerAndCleanupReadOwnerFromAnotherThread_ShouldNotHoldGate()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var readers = new List<Task>();
        var observed = new List<bool>();

        void ReadOwner()
        {
            using var signal = new ManualResetEventSlim();
            var reader = Task.Run(() =>
            {
                observed.Add(lifetime.IsRetired);
                signal.Set();
            }, ct);
            readers.Add(reader);
            if (!signal.Wait(ObservationTimeout, ct))
                throw new TimeoutException("An external callback ran while admission was locked.");
        }

        await ObserveAsync(lifetime.RunAsync(_ =>
        {
            ReadOwner();
            return Task.CompletedTask;
        }, ct));
        await ObserveAsync(lifetime.RetireAsync(ReadOwner).AsTask());
        await ObserveAsync(Task.WhenAll(readers));
        observed.Should().Equal(false, true);
    }

    [Fact]
    public async Task RunAsync_WhenProducerThrowsSynchronously_ShouldSurfaceFailureAndStillRetire()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var failure = new InvalidOperationException("Synchronous producer failed.");
        var cleanupCount = 0;

        var operation = lifetime.RunAsync<int>(_ => throw failure, ct);

        (await Assert.ThrowsAsync<InvalidOperationException>(() => ObserveAsync(operation))).Should().BeSameAs(failure);
        await lifetime.RetireAsync(() => cleanupCount++);
        cleanupCount.Should().Be(1);
    }

    [Fact]
    public async Task TryRunAsync_WhenActiveOrRetired_ShouldReportAdmissionWithoutThrowingWhenRetired()
    {
        var ct = TestContext.Current.CancellationToken;
        var lifetime = new OperationLifetime();
        var ran = false;
        var admitted = lifetime.TryRunAsync(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, out var activeOperation, ct);

        admitted.Should().BeTrue();
        await ObserveAsync(activeOperation);
        ran.Should().BeTrue();

        await lifetime.RetireAsync();

        var afterRetireRan = false;
        var rejected = lifetime.TryRunAsync(_ =>
        {
            afterRetireRan = true;
            return Task.CompletedTask;
        }, out var retiredOperation, ct);

        rejected.Should().BeFalse();
        retiredOperation.Should().BeSameAs(Task.CompletedTask);
        afterRetireRan.Should().BeFalse();
    }

    private static Task ObserveAsync(Task task) => task.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
    private static Task<T> ObserveAsync<T>(Task<T> task) => task.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
    private static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
