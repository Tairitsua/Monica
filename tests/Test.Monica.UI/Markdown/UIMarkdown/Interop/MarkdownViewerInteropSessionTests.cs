using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.Markdown.UI.UIMarkdown.Interop;
using Monica.UI.Hosting;
using Test.Monica.Markdown.Support;
using Xunit;

namespace Test.Monica.Markdown.UIMarkdown.Interop;

public sealed class MarkdownViewerInteropSessionTests
{
    private const string MARKDOWN_LAYOUT_MODULE_PATH =
        "./_content/Monica.Markdown.UI/js/markdown-layout.js";

    [Fact]
    public async Task InitializeAsync_WhenDisposedDuringModuleImport_ShouldDisposeLateModuleWithoutCreatingSession()
    {
        var eventLog = new JsInteropEventLog();
        var import = new ControlledJsOperation(eventLog, "runtime.import");
        var module = new ControlledJsObjectReference(eventLog, "module");
        var runtime = new ControlledJsRuntime(eventLog, import, MARKDOWN_LAYOUT_MODULE_PATH);
        using var browser = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var session = new MarkdownViewerInteropSession(runtime, browser, _ => Task.CompletedTask);

        var initialization = session.InitializeAsync(default, MARKDOWN_LAYOUT_MODULE_PATH);
        await import.Started.WaitAsync(TestContext.Current.CancellationToken);

        var disposal = session.DisposeAsync().AsTask();
        disposal.IsCompleted.Should().BeFalse();
        import.Complete(module);

        await AwaitExpectedCancellationAsync(initialization);
        await disposal;

        module.Invocations.Should().BeEmpty();
        module.DisposeCount.Should().Be(1);
        eventLog.Events.Should().ContainInOrder(
            "runtime.import:completed",
            "module.dispose");
    }

    [Fact]
    public async Task InitializeAsync_WhenDisposedDuringSessionCreation_ShouldShutdownAndDisposeLateSession()
    {
        using var fixture = new InteropFixture();
        fixture.Import.Complete(fixture.Module);
        var createSession = fixture.Module.Plan("createMarkdownViewerSession");
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Complete();

        var initialization = fixture.Session.InitializeAsync(default, MARKDOWN_LAYOUT_MODULE_PATH);
        await createSession.Started.WaitAsync(TestContext.Current.CancellationToken);

        var disposal = fixture.Session.DisposeAsync().AsTask();
        disposal.IsCompleted.Should().BeFalse();
        createSession.Complete(fixture.ViewerSession);

        await AwaitExpectedCancellationAsync(initialization);
        await disposal;

        fixture.ViewerSession.Invocations.Should().ContainSingle(invocation =>
            invocation.Identifier == "shutdown");
        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
        fixture.EventLog.Events.Should().ContainInOrder(
            "module.createMarkdownViewerSession:completed",
            "viewer.shutdown:started",
            "viewer.shutdown:completed",
            "viewer.dispose",
            "module.dispose");
    }

    [Fact]
    public async Task InitializeAsync_WhenCircuitDisconnectsDuringSessionCreation_ShouldReleaseModule()
    {
        using var fixture = new InteropFixture();
        fixture.Import.Complete(fixture.Module);
        var createSession = fixture.Module.Plan("createMarkdownViewerSession");
        createSession.Fail(new JSDisconnectedException("Circuit disconnected."));

        await fixture.Session.InitializeAsync(default, MARKDOWN_LAYOUT_MODULE_PATH);

        fixture.Module.DisposeCount.Should().Be(1);
        fixture.ViewerSession.DisposeCount.Should().Be(0);
        await fixture.Session.DisposeAsync();
        fixture.Module.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task ClearSearchHitAsync_WhenDisposedDuringInvocation_ShouldDrainInvocationBeforeTeardown()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var clearSearchHit = fixture.ViewerSession.Plan("clearSearchHit");
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Complete();

        var invocation = fixture.Session.ClearSearchHitAsync();
        await clearSearchHit.Started.WaitAsync(TestContext.Current.CancellationToken);

        var disposal = fixture.Session.DisposeAsync().AsTask();
        disposal.IsCompleted.Should().BeFalse();
        fixture.ViewerSession.DisposeCount.Should().Be(0);
        clearSearchHit.Complete();

        await AwaitExpectedCancellationAsync(invocation);
        await disposal;

        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
        fixture.EventLog.Events.Should().ContainInOrder(
            "viewer.clearSearchHit:completed",
            "viewer.shutdown:started",
            "viewer.shutdown:completed",
            "viewer.dispose",
            "module.dispose");
    }

    [Fact]
    public async Task DisposeAsync_WhenCalledConcurrently_ShouldTeardownExactlyOnce()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Complete();

        var disposals = Enumerable.Range(0, 8)
            .Select(_ => fixture.Session.DisposeAsync().AsTask())
            .ToArray();

        await Task.WhenAll(disposals);

        fixture.ViewerSession.Invocations.Should().ContainSingle(invocation =>
            invocation.Identifier == "shutdown");
        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task DisposeAsync_WhenShutdownFails_ShouldReleaseReferencesAndPropagateFailure()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Fail(new JSException("Viewer shutdown failed."));

        var action = () => fixture.Session.DisposeAsync().AsTask();

        await action.Should().ThrowAsync<JSException>()
            .WithMessage("Viewer shutdown failed.");
        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task Calls_WhenDisposalCompleted_ShouldNotUseDisposedReferences()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Complete();
        await fixture.Session.DisposeAsync();
        var runtimeInvocationCount = fixture.Runtime.InvocationCount;
        var viewerInvocationCount = fixture.ViewerSession.Invocations.Count;

        await fixture.Session.InitializeAsync(default, MARKDOWN_LAYOUT_MODULE_PATH);
        await fixture.Session.ClearSearchHitAsync();
        await fixture.Session.RefreshHeadingTrackerAsync([], null);

        fixture.Runtime.InvocationCount.Should().Be(runtimeInvocationCount);
        fixture.ViewerSession.Invocations.Should().HaveCount(viewerInvocationCount);
        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task OnHashChangedAsync_WhenTrackerIsInvalidated_ShouldIgnorePreviousHeading()
    {
        var publishedHeadings = new List<string?>();
        using var fixture = await InteropFixture.CreateInitializedAsync(anchor =>
        {
            publishedHeadings.Add(anchor);
            return Task.CompletedTask;
        });
        var firstTrack = fixture.ViewerSession.Plan("observeActiveHeading");
        firstTrack.Complete();
        await fixture.Session.RefreshHeadingTrackerAsync([], "first");
        var previousVersion = (int)fixture.ViewerSession.Invocations.Last().Arguments[2]!;

        fixture.Session.InvalidateHeadingTracker();
        await fixture.Session.OnHashChangedAsync("previous-heading", previousVersion);

        var nextTrack = fixture.ViewerSession.Plan("observeActiveHeading");
        nextTrack.Complete();
        await fixture.Session.RefreshHeadingTrackerAsync([], "next");
        var currentVersion = (int)fixture.ViewerSession.Invocations.Last().Arguments[2]!;
        await fixture.Session.OnHashChangedAsync("current-heading", currentVersion);

        publishedHeadings.Should().Equal("current-heading");
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Complete();
        await fixture.Session.DisposeAsync();
    }

    [Fact]
    public async Task OnHashChangedAsync_WhenDisposed_ShouldIgnoreLateCallback()
    {
        var callbackCount = 0;
        using var fixture = await InteropFixture.CreateInitializedAsync(_ =>
        {
            callbackCount++;
            return Task.CompletedTask;
        });
        var callbackReference = fixture.Module.Invocations
            .Single(invocation => invocation.Identifier == "createMarkdownViewerSession")
            .Arguments
            .OfType<DotNetObjectReference<MarkdownViewerInteropSession>>()
            .Single();
        var callbackTarget = callbackReference.Value;

        await callbackTarget.OnHashChangedAsync("before-disposal", trackerVersion: 0);
        callbackCount.Should().Be(1);
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Complete();
        await fixture.Session.DisposeAsync();

        await callbackTarget.OnHashChangedAsync("after-disposal", trackerVersion: 0);

        callbackCount.Should().Be(1);
    }

    [Fact]
    public async Task OnHashChangedAsync_WhenDisposalHasStarted_ShouldIgnoreCallbackBeforeShutdownCompletes()
    {
        var callbackCount = 0;
        using var fixture = await InteropFixture.CreateInitializedAsync(_ =>
        {
            callbackCount++;
            return Task.CompletedTask;
        });
        var callbackReference = fixture.Module.Invocations
            .Single(invocation => invocation.Identifier == "createMarkdownViewerSession")
            .Arguments
            .OfType<DotNetObjectReference<MarkdownViewerInteropSession>>()
            .Single();
        var callbackTarget = callbackReference.Value;
        var shutdown = fixture.ViewerSession.Plan("shutdown");

        var disposal = fixture.Session.DisposeAsync().AsTask();
        await shutdown.Started.WaitAsync(TestContext.Current.CancellationToken);

        await callbackTarget.OnHashChangedAsync("during-shutdown", trackerVersion: 0);

        callbackCount.Should().Be(0);
        fixture.ViewerSession.DisposeCount.Should().Be(0);
        fixture.Module.DisposeCount.Should().Be(0);
        shutdown.Complete();
        await disposal;
        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
    }

    private static async Task AwaitExpectedCancellationAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Fact]
    public async Task OnViewportChanged_WhenDisposalStartsDuringCallback_ShouldDrainAndRejectLateDimensions()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        using var fixture = await InteropFixture.CreateInitializedAsync(viewportChangedAsync: (_, _) =>
        {
            count++;
            started.TrySetResult();
            return completion.Task;
        });
        var callback = fixture.Session.OnViewportChanged(1300, 700);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        var first = fixture.Session.DisposeAsync().AsTask();
        var second = fixture.Session.DisposeAsync().AsTask();
        first.IsCompleted.Should().BeFalse();
        completion.TrySetResult();
        await shutdown.Started.WaitAsync(TestContext.Current.CancellationToken);
        await fixture.Session.OnViewportChanged(889, 540);
        count.Should().Be(1);
        shutdown.Complete();
        await Task.WhenAll(callback, first, second);
        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task RevealDocumentHeadingAsync_WhenSourceIncludesCulture_ShouldForwardPhysicalSourceAndDrain()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var reveal = fixture.ViewerSession.Plan("revealDocumentHeading");
        var invocation = fixture.Session.RevealDocumentHeadingAsync("docs", "zh-CN/guide.md", "zh-CN");
        await reveal.Started.WaitAsync(TestContext.Current.CancellationToken);
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        var disposal = fixture.Session.DisposeAsync().AsTask();
        disposal.IsCompleted.Should().BeFalse();
        fixture.ViewerSession.Invocations.Last().Arguments.Should().Equal("docs", "zh-CN/guide.md", "zh-CN");
        reveal.Complete();
        await shutdown.Started.WaitAsync(TestContext.Current.CancellationToken);
        shutdown.Complete();
        await Task.WhenAll(invocation, disposal);
        await fixture.Session.RevealDocumentHeadingAsync("other", "guide.md", null);
        fixture.ViewerSession.Invocations.Should().HaveCount(2);
    }

    [Fact]
    public async Task DisposeAsync_WhenShutdownFails_ShouldPropagateFailureToConcurrentRetirementCallers()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        var first = fixture.Session.DisposeAsync().AsTask();
        await shutdown.Started.WaitAsync(TestContext.Current.CancellationToken);
        var second = fixture.Session.DisposeAsync().AsTask();
        shutdown.Fail(new JSException("Shutdown failed."));

        await ((Func<Task>)(() => first)).Should().ThrowAsync<JSException>();
        await ((Func<Task>)(() => second)).Should().ThrowAsync<JSException>();
        fixture.Module.DisposeCount.Should().Be(1);
        fixture.ViewerSession.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task DisposeAsync_WhenCircuitClosesDuringShutdown_ShouldRetireTheViewerWithoutFurtherCalls()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var shutdown = fixture.ViewerSession.Plan("shutdown", observeCancellation: true);

        var disposal = fixture.Session.DisposeAsync().AsTask();
        await shutdown.Started.WaitAsync(TestContext.Current.CancellationToken);
        await fixture.Browser.OnCircuitClosedAsync(null!, CancellationToken.None);
        await disposal.WaitAsync(TestContext.Current.CancellationToken);

        fixture.ViewerSession.DisposeCount.Should().Be(0);
        fixture.Module.DisposeCount.Should().Be(0);
    }

    [Fact]
    public async Task DisposeAsync_WhenShutdownIsCancelledOnALiveCircuit_ShouldStillReleaseBothReferences()
    {
        using var fixture = await InteropFixture.CreateInitializedAsync();
        var shutdown = fixture.ViewerSession.Plan("shutdown");
        shutdown.Fail(new OperationCanceledException());

        Func<Task> dispose = () => fixture.Session.DisposeAsync().AsTask();
        await dispose.Should().ThrowAsync<OperationCanceledException>();

        fixture.ViewerSession.DisposeCount.Should().Be(1);
        fixture.Module.DisposeCount.Should().Be(1);
    }

    private sealed class InteropFixture : IDisposable
    {
        internal UIBrowserLifetime Browser { get; } = new(Options.Create(new CircuitOptions()));

        public void Dispose() => Browser.Dispose();

        internal InteropFixture(Func<string?, Task>? hashChangedAsync = null, Func<double, double, Task>? viewportChangedAsync = null)
        {
            EventLog = new JsInteropEventLog();
            Import = new ControlledJsOperation(EventLog, "runtime.import");
            Runtime = new ControlledJsRuntime(EventLog, Import, MARKDOWN_LAYOUT_MODULE_PATH);
            Module = new ControlledJsObjectReference(EventLog, "module");
            ViewerSession = new ControlledJsObjectReference(EventLog, "viewer");
            Session = new MarkdownViewerInteropSession(
                Runtime,
                Browser,
                hashChangedAsync ?? (_ => Task.CompletedTask), viewportChangedAsync);
        }

        internal JsInteropEventLog EventLog { get; }

        internal ControlledJsOperation Import { get; }

        internal ControlledJsRuntime Runtime { get; }

        internal ControlledJsObjectReference Module { get; }

        internal ControlledJsObjectReference ViewerSession { get; }

        internal MarkdownViewerInteropSession Session { get; }

        internal static async Task<InteropFixture> CreateInitializedAsync(
            Func<string?, Task>? hashChangedAsync = null, Func<double, double, Task>? viewportChangedAsync = null)
        {
            var fixture = new InteropFixture(hashChangedAsync, viewportChangedAsync);
            fixture.Import.Complete(fixture.Module);
            var createSession = fixture.Module.Plan("createMarkdownViewerSession");
            createSession.Complete(fixture.ViewerSession);

            await fixture.Session.InitializeAsync(default, MARKDOWN_LAYOUT_MODULE_PATH);
            fixture.Module.Invocations.Should().ContainSingle(invocation =>
                invocation.Identifier == "createMarkdownViewerSession");
            return fixture;
        }
    }
}
