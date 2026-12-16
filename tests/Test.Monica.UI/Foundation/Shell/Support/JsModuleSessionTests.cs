using AwesomeAssertions;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;
using Monica.UI.Hosting;
using Microsoft.JSInterop;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class JsModuleSessionTests
{
    [Fact]
    public async Task InvokeAsync_WhenCallsOverlap_ShouldImportModuleOnce()
    {
        var module = new CountingJsModule();
        var runtime = new ImmediateJsRuntime(module);
        await using var session = new JsModuleSession(runtime, "./module.js");

        await Task.WhenAll(
            session.InvokeAsync<int>("read").AsTask(),
            session.InvokeAsync<int>("read").AsTask(),
            session.InvokeAsync<int>("read").AsTask());

        runtime.ImportCount.Should().Be(1);
        module.InvocationCount.Should().Be(3);
    }

    [Fact]
    public async Task DisposeAsync_WhenImportCompletesLate_ShouldDisposeLateReference()
    {
        var module = new CountingJsModule();
        var runtime = new DelayedJsRuntime();
        var session = new JsModuleSession(runtime, "./module.js");

        var invocation = session.InvokeAsync<int>("read").AsTask();
        await runtime.ImportStarted;
        var disposal = session.DisposeAsync().AsTask();

        runtime.CompleteImport(module);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => invocation);
        await disposal;
        module.DisposeCount.Should().Be(1);
        module.InvocationCount.Should().Be(0);
    }

    [Fact]
    public async Task PermanentClosure_CancelsAnUnacknowledgedCallAndReleasesTheDrain()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var module = new PendingModule();
        var runtime = new ImmediateJsRuntime(module);
        await using var session = new JsModuleSession(runtime, "./module.js", lifetime);

        var pending = session.InvokeAsync<int>("read").AsTask();
        await lifetime.OnConnectionDownAsync(null!, CancellationToken.None);
        Assert.False(pending.IsCompleted);
        await lifetime.OnConnectionUpAsync(null!, CancellationToken.None);
        Assert.False(lifetime.Closed.IsCancellationRequested);
        var drain = session.DisposeAsync().AsTask();
        Assert.False(drain.IsCompleted);

        await lifetime.OnCircuitClosedAsync(null!, CancellationToken.None);
        await Assert.ThrowsAsync<JSDisconnectedException>(() => pending);
        await drain.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(module.Disposed);
    }

    [Fact]
    public async Task LiveCircuit_StillHonorsTheConfiguredCallTimeout()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions
        {
            JSInteropDefaultCallTimeout = TimeSpan.FromMilliseconds(50)
        }));
        var module = new PendingModule();
        var runtime = new ImmediateJsRuntime(module);
        await using var session = new JsModuleSession(runtime, "./module.js", lifetime);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.InvokeAsync<int>("read").AsTask());
        Assert.False(lifetime.Closed.IsCancellationRequested);
        await session.DisposeAsync();
        Assert.True(module.Disposed);
    }

    [Fact]
    public async Task PendingReferenceRelease_StopsWaitingOnlyWhenTheCircuitRetires()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new CountingJsModule(release.Task);
        var session = new JsModuleSession(new ImmediateJsRuntime(module), "./module.js", lifetime);
        await session.InvokeAsync<int>("read");

        var disposal = session.DisposeAsync().AsTask();
        module.DisposeCount.Should().Be(1);
        await lifetime.OnConnectionDownAsync(null!, CancellationToken.None);
        Assert.False(disposal.IsCompleted);

        await lifetime.OnCircuitClosedAsync(null!, CancellationToken.None);
        await disposal.WaitAsync(TestContext.Current.CancellationToken);
        release.SetResult();
        await session.DisposeAsync();
        module.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task LiveCircuit_DoesNotHideAnUnexpectedReferenceReleaseCancellation()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var module = new CountingJsModule(Task.FromCanceled(new CancellationToken(canceled: true)));
        var session = new JsModuleSession(new ImmediateJsRuntime(module), "./module.js", lifetime);
        await session.InvokeAsync<int>("read");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.DisposeAsync().AsTask());
        Assert.False(lifetime.Closed.IsCancellationRequested);
    }

    private sealed class PendingModule : IJSObjectReference
    {
        public bool Disposed { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => throw new InvalidOperationException("Expected the circuit token.");

        public async ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return default!;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ImmediateJsRuntime(IJSObjectReference module) : IJSRuntime
    {
        public int ImportCount { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            identifier.Should().Be("import");
            ImportCount++;
            return ValueTask.FromResult((TValue)module);
        }
    }

    private sealed class DelayedJsRuntime : IJSRuntime
    {
        private readonly TaskCompletionSource _importStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<IJSObjectReference> _module = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ImportStarted => _importStarted.Task;

        public void CompleteImport(IJSObjectReference module) => _module.SetResult(module);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            identifier.Should().Be("import");
            _importStarted.SetResult();
            return new ValueTask<TValue>(CompleteAsync<TValue>());
        }

        private async Task<TValue> CompleteAsync<TValue>() => (TValue)await _module.Task;
    }

    private sealed class CountingJsModule(Task? release = null) : IJSObjectReference
    {
        public int InvocationCount { get; private set; }
        public int DisposeCount { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            InvocationCount++;
            return ValueTask.FromResult((TValue)(object)1);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return release is null ? ValueTask.CompletedTask : new ValueTask(release);
        }
    }
}
