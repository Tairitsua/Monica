using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.Logging.UI.UILogging.Components;
using Monica.Logging.UI.UILogging.Models;
using Monica.UI.Hosting;
using Xunit;

namespace Test.Monica.UI.Logging.Components;

/// <summary>Exercises the viewer's public capture and disposal paths without rendering a component tree.</summary>
public sealed class LogViewerLifetimeTests
{
    [Theory]
    [InlineData("MoHost.module")]
    [InlineData("getViewerPosition")]
    [InlineData("release")]
    public async Task Permanent_closure_drains_pending_interop_while_transport_loss_keeps_it_alive(string stage)
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var runtime = new BlockedRuntime(stage);
        var viewer = new Viewer(runtime, lifetime);
        var capture = viewer.CapturePositionAsync();
        var retirement = viewer.DisposeAsync().AsTask();

        await lifetime.OnConnectionDownAsync(null!, CancellationToken.None);
        Assert.False(retirement.IsCompleted);
        await lifetime.OnConnectionUpAsync(null!, CancellationToken.None);
        Assert.False(retirement.IsCompleted);
        await lifetime.OnCircuitClosedAsync(null!, CancellationToken.None);

        await retirement.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Null(await capture);
        Assert.Null(await viewer.CapturePositionAsync());
        await viewer.DisposeAsync();
        Assert.Equal(stage == "release" ? 1 : 0, runtime.Releases);
        runtime.Resume.TrySetResult();
    }

    [Fact]
    public async Task A_late_import_is_released_once_and_never_dispatches_to_the_retired_viewer()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var runtime = new BlockedRuntime("MoHost.module");
        var viewer = new Viewer(runtime, lifetime);
        var first = viewer.CapturePositionAsync();
        var queued = viewer.CapturePositionAsync();
        var retirement = viewer.DisposeAsync();
        Assert.False(retirement.IsCompleted);

        runtime.Resume.SetResult();
        await retirement;
        Assert.Null(await first);
        Assert.Null(await queued);
        Assert.Equal(0, runtime.Reads);
        Assert.Equal(1, runtime.Releases);
    }

    [Fact]
    public async Task A_live_position_timeout_is_visible_to_the_caller()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions
        {
            JSInteropDefaultCallTimeout = TimeSpan.FromMilliseconds(50)
        }));
        var runtime = new BlockedRuntime("getViewerPosition");
        await using var viewer = new Viewer(runtime, lifetime);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(viewer.CapturePositionAsync);
        Assert.False(lifetime.Closed.IsCancellationRequested);
        Assert.Equal(1, runtime.Reads);
    }

    [Fact]
    public async Task A_live_module_release_cancellation_is_not_a_successful_retirement()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var runtime = new BlockedRuntime("release");
        var viewer = new Viewer(runtime, lifetime);
        Assert.Null(await viewer.CapturePositionAsync());
        var retirement = viewer.DisposeAsync().AsTask();
        runtime.Resume.SetCanceled(new CancellationToken(canceled: true));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => retirement);
        Assert.False(lifetime.Closed.IsCancellationRequested);
        Assert.Equal(1, runtime.Releases);
    }

    private sealed class Viewer : LogViewer
    {
        public Viewer(IJSRuntime runtime, UIBrowserLifetime lifetime)
        {
            Inject("JsRuntime", runtime);
            Inject("BrowserLifetime", lifetime);
            Inject("Logger", NullLogger<LogViewer>.Instance);
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(Source)] = new LogSourceIdentity("test.log", "test.log", "test"),
                [nameof(Lines)] = new[] { LogLineViewModel.FromRaw("entry") }
            }).SetParameterProperties(this);
            OnInitialized();
        }

        private void Inject(string name, object service)
            => typeof(LogViewer).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(this, service);
    }

    private sealed class BlockedRuntime(string stage) : IJSRuntime, IJSObjectReference
    {
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Reads { get; private set; }
        public int Releases { get; private set; }

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
            => throw new InvalidOperationException("Browser calls must carry their circuit deadline.");

        public async ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
        {
            Assert.True(token.CanBeCanceled);
            if (identifier == "getViewerPosition") Reads++;
            if (stage == identifier) await Resume.Task.WaitAsync(token);
            return identifier == "MoHost.module" ? (T)(object)this : default!;
        }

        public ValueTask DisposeAsync()
        {
            Releases++;
            return stage == "release" ? new ValueTask(Resume.Task) : ValueTask.CompletedTask;
        }
    }
}
