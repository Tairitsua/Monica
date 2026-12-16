using AwesomeAssertions;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;
using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Shell.Components.Layout;
using Test.Monica.UI.UIModuleSystem;
using Xunit;

namespace Test.Monica.UI.Shell.Components.Layout;

public sealed class NavBarLayoutInteropSessionTests
{
    [Fact]
    public async Task Concurrent_initializations_share_one_observer()
    {
        var pending = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ControlledJsReference((_, _) => new(pending.Task));
        using var lifetime = CreateLifetime();
        await using var session = new NavBarLayoutInteropSession(runtime, new NavBar(), lifetime);

        var first = InitializeAsync(session);
        var second = InitializeAsync(session);
        pending.SetResult(new ControlledJsReference());
        await Task.WhenAll(first, second);

        runtime.InvocationIdentifiers.Should().Equal("MoShell.createNavBarLayoutObserver");
    }

    [Fact]
    public async Task Temporary_disconnect_preserves_creation_until_permanent_closure_unblocks_disposal()
    {
        using var lifetime = CreateLifetime();
        var runtime = new PendingRuntime();
        var session = new NavBarLayoutInteropSession(runtime, new NavBar(), lifetime);

        var initialization = InitializeAsync(session);
        await lifetime.OnConnectionDownAsync(null!, CancellationToken.None);
        var disposal = session.DisposeAsync().AsTask();
        disposal.IsCompleted.Should().BeFalse();
        runtime.Callback!.Value.Should().NotBeNull();

        await lifetime.OnCircuitClosedAsync(null!, CancellationToken.None);
        await Task.WhenAll(initialization, disposal).WaitAsync(TestContext.Current.CancellationToken);
        Action readCallback = () => _ = runtime.Callback!.Value;
        readCallback.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task Dispose_during_late_observer_creation_releases_every_late_reference()
    {
        var observerCreationStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observerCreationCompletion = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new ControlledJsReference();
        DotNetObjectReference<NavBar>? callbackReference = null;
        var runtime = new ControlledJsReference((identifier, arguments) =>
        {
            identifier.Should().Be("MoShell.createNavBarLayoutObserver");
            callbackReference = (DotNetObjectReference<NavBar>)arguments![4]!;
            observerCreationStarted.TrySetResult(true);
            return new ValueTask<object?>(observerCreationCompletion.Task);
        });
        using var lifetime = CreateLifetime();
        var session = new NavBarLayoutInteropSession(runtime, new NavBar(), lifetime);

        var initialization = InitializeAsync(session);
        await observerCreationStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        var disposal = session.DisposeAsync().AsTask();
        observerCreationCompletion.SetResult(observer);
        await Task.WhenAll(initialization, disposal);

        observer.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        observer.DisposeCalls.Should().Be(1);
        callbackReference.Should().NotBeNull();
        Action readDisposedCallback = () => _ = callbackReference!.Value;
        readDisposedCallback.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task Concurrent_repeated_disposal_waits_for_one_complete_cleanup()
    {
        var observer = new ControlledJsReference();
        var runtime = new ControlledJsReference((_, _) => ValueTask.FromResult<object?>(observer));
        using var lifetime = CreateLifetime();
        var session = new NavBarLayoutInteropSession(runtime, new NavBar(), lifetime);
        await InitializeAsync(session);

        var disposals = Enumerable.Range(0, 8)
            .Select(_ => session.DisposeAsync().AsTask())
            .ToArray();
        await Task.WhenAll(disposals);

        observer.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        observer.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Circuit_loss_during_cleanup_does_not_interrupt_session_disposal()
    {
        var observer = new ControlledJsReference(
            invoke: (_, _) => ValueTask.FromException<object?>(
                new JSDisconnectedException("circuit disconnected")),
            dispose: () => ValueTask.FromException(
                new JSDisconnectedException("circuit disconnected")));
        var runtime = new ControlledJsReference((_, _) => ValueTask.FromResult<object?>(observer));
        using var lifetime = CreateLifetime();
        var session = new NavBarLayoutInteropSession(runtime, new NavBar(), lifetime);
        await InitializeAsync(session);

        Func<Task> dispose = () => session.DisposeAsync().AsTask();

        await dispose.Should().NotThrowAsync();
        observer.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        observer.DisposeCalls.Should().Be(1);
    }

    private static UIBrowserLifetime CreateLifetime() => new(Options.Create(new CircuitOptions()));

    private static Task InitializeAsync(NavBarLayoutInteropSession session) =>
        session.InitializeAsync(default(ElementReference), default, 6, 8);

    private sealed class PendingRuntime : IJSRuntime
    {
        public DotNetObjectReference<NavBar>? Callback { get; private set; }

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
            => throw new InvalidOperationException("Expected the circuit token.");

        public async ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Callback = (DotNetObjectReference<NavBar>)args![^1]!;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return default!;
        }
    }
}
