using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.Core.UI.Localization;
using Monica.Core.UI.UIModuleSystem.Components;
using Monica.Core.UI.UIModuleSystem.State;
using Monica.Core.UI.UIModuleSystem.Support;
using Monica.Testing.Localization;
using Monica.UI.Hosting;
using Xunit;
using TestContext = Xunit.TestContext;

namespace Test.Monica.UI.UIModuleSystem;

public sealed class ModuleDependencyGraphInteropSessionTests : IDisposable
{
    private readonly UIBrowserLifetime _browser = new(Options.Create(new CircuitOptions()));

    public void Dispose() => _browser.Dispose();

    private const string GRAPH_MODULE_PATH = "./_content/Monica.Core.UI/js/module-dependency-graph.js";

    [Fact]
    public async Task Component_disposal_during_retry_waits_for_browser_cleanup_before_releasing_callback()
    {
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new ControlledJsReference(async (identifier, _) =>
        {
            if (identifier == "update") throw new JSException("Graph update failed");
            identifier.Should().Be("dispose");
            cleanupStarted.TrySetResult();
            await cleanupRelease.Task;
            return null;
        });
        DotNetObjectReference<ModuleDependencyGraphCanvas>? capturedCallback = null;
        var module = new ControlledJsReference((identifier, arguments) =>
        {
            identifier.Should().Be("createGraph");
            capturedCallback = Assert.IsType<DotNetObjectReference<ModuleDependencyGraphCanvas>>(arguments![2]);
            return ValueTask.FromResult<object?>(handle);
        });
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton(_browser);
        context.Services.AddSingleton<IStringLocalizer<ModuleSystemResource>, EchoStringLocalizer<ModuleSystemResource>>();
        context.Services.AddSingleton<IJSRuntime>(new TestJsModuleRuntime(context.JSInterop.JSRuntime,
            GRAPH_MODULE_PATH, module, "MoHost.module"));
        context.SetRendererInfo(new RendererInfo("Server", true));
        var snapshot = ModuleSystemWorkbenchTestData.Snapshot();
        var cut = context.Render<ModuleDependencyGraphCanvas>(parameters => parameters
            .Add(canvas => canvas.Revision, snapshot.Revision)
            .Add(canvas => canvas.Nodes, snapshot.Modules));
        cut.WaitForAssertion(() => module.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("createGraph"));
        var canvas = cut.Instance;
        var callbackReference = Assert.IsType<DotNetObjectReference<ModuleDependencyGraphCanvas>>(capturedCallback);

        cut.Render(parameters => parameters.Add(component => component.SearchText, "changed"));
        var retry = cut.WaitForElement("[role='alert'] button").ClickAsync();
        Task? disposal = null;
        try
        {
            await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await cut.InvokeAsync(() => { disposal = canvas.DisposeAsync().AsTask(); });
            disposal!.IsCompleted.Should().BeFalse();
            callbackReference.Value.Should().BeSameAs(canvas);
        }
        finally
        {
            cleanupRelease.TrySetResult();
            await Task.WhenAll(retry, disposal ?? Task.CompletedTask);
        }

        Action readReleasedCallback = () => _ = callbackReference.Value;
        readReleasedCallback.Should().Throw<ObjectDisposedException>();
        handle.InvocationIdentifiers.Should().Equal("update", "dispose");
        handle.DisposeCalls.Should().Be(1);
        module.DisposeCalls.Should().Be(1);

        Func<Task> disposeAgain = async () => await canvas.DisposeAsync();
        await disposeAgain.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Two_graph_sessions_own_distinct_handles_and_cleanup_only_their_own_instance()
    {
        var firstHandle = new ControlledJsReference();
        var secondHandle = new ControlledJsReference();
        var firstModule = CreateModule(firstHandle);
        var secondModule = CreateModule(secondHandle);
        var modules = new Queue<IJSObjectReference>([firstModule, secondModule]);
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult(modules.Dequeue()));
        await using var first = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);
        await using var second = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);

        await first.RenderAsync(default(ElementReference), new { nodes = Array.Empty<object>() }, "first", new object());
        await second.RenderAsync(default(ElementReference), new { nodes = Array.Empty<object>() }, "second", new object());
        await first.DisposeAsync();

        firstHandle.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        firstHandle.DisposeCalls.Should().Be(1);
        secondHandle.InvocationIdentifiers.Should().BeEmpty();
        secondHandle.DisposeCalls.Should().Be(0);

        await second.DisposeAsync();
        secondHandle.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        secondHandle.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Dispose_during_late_import_releases_the_imported_module_without_creating_a_graph()
    {
        var importCompletion = new TaskCompletionSource<IJSObjectReference>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var importStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new ControlledJsReference();
        var runtime = ControlledJsRuntime.ForDocument(() =>
        {
            importStarted.TrySetResult(true);
            return new ValueTask<IJSObjectReference>(importCompletion.Task);
        });
        var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);

        var render = session.RenderAsync(default, new { }, "late-import", new object());
        await importStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        var dispose = session.DisposeAsync().AsTask();
        importCompletion.SetResult(module);
        await Task.WhenAll(render, dispose);

        module.InvocationIdentifiers.Should().BeEmpty();
        module.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Dispose_during_late_handle_creation_releases_the_late_handle_and_module()
    {
        var createCompletion = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var createStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new ControlledJsReference();
        var module = new ControlledJsReference((identifier, _) =>
        {
            identifier.Should().Be("createGraph");
            createStarted.TrySetResult(true);
            return new ValueTask<object?>(createCompletion.Task);
        });
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);

        var render = session.RenderAsync(default, new { }, "late-handle", new object());
        await createStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        var dispose = session.DisposeAsync().AsTask();
        createCompletion.SetResult(handle);
        await Task.WhenAll(render, dispose);

        handle.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        handle.DisposeCalls.Should().Be(1);
        module.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_repeated_disposal_waits_for_one_safe_cleanup()
    {
        var cleanupStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new ControlledJsReference(
            invoke: async (_, _) =>
            {
                cleanupStarted.TrySetResult(true);
                await cleanupRelease.Task;
                throw new JSException("context destroyed");
            },
            dispose: () => ValueTask.FromException(new JSException("context destroyed")));
        var module = CreateModule(
            handle,
            dispose: () => ValueTask.FromException(new JSException("context destroyed")));
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);
        await session.RenderAsync(default, new { }, "circuit-loss", new object());

        var disposals = Enumerable.Range(0, 8)
            .Select(_ => session.DisposeAsync().AsTask())
            .ToArray();
        await cleanupStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        disposals.Should().OnlyContain(static disposal => !disposal.IsCompleted);
        cleanupRelease.SetResult(true);

        Func<Task> awaitAll = () => Task.WhenAll(disposals);
        await awaitAll.Should().NotThrowAsync();
        handle.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        handle.DisposeCalls.Should().Be(1);
        module.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Circuit_disconnection_during_graph_and_module_cleanup_is_safe()
    {
        var handle = new ControlledJsReference(
            invoke: (_, _) => ValueTask.FromException<object?>(
                new JSDisconnectedException("circuit disconnected")),
            dispose: () => ValueTask.FromException(
                new JSDisconnectedException("circuit disconnected")));
        var module = CreateModule(
            handle,
            dispose: () => ValueTask.FromException(
                new JSDisconnectedException("circuit disconnected")));
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);
        await session.RenderAsync(default, new { }, "circuit-disconnected", new object());

        Func<Task> dispose = async () => await session.DisposeAsync();

        await dispose.Should().NotThrowAsync();
        handle.InvocationIdentifiers.Should().ContainSingle().Which.Should().Be("dispose");
        handle.DisposeCalls.Should().Be(1);
        module.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Circuit_disconnection_during_a_late_render_is_safe()
    {
        var runtime = ControlledJsRuntime.ForDocument(() =>
            ValueTask.FromException<IJSObjectReference>(
                new JSDisconnectedException("circuit disconnected")));
        await using var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);

        Func<Task> render = async () =>
        {
            var outcome = await session.RenderAsync(default, new { }, "disconnected-render", new object());
            outcome.Should().Be(ModuleDependencyGraphRenderOutcome.Cancelled);
        };

        await render.Should().NotThrowAsync();
        runtime.ImportCalls.Should().Be(1);
    }

    [Fact]
    public async Task Graph_commands_are_sent_only_to_the_owned_instance_handle()
    {
        var handle = new ControlledJsReference();
        var module = CreateModule(handle);
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        await using var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);

        await session.RenderAsync(default, new { }, "commands", new object());
        await session.InvokeAsync("zoomIn");
        await session.InvokeAsync("focus", "module-id");

        handle.InvocationIdentifiers.Should().Equal("zoomIn", "focus");
    }

    [Fact]
    public async Task Render_WhenGraphCreationFails_ShouldReturnFailureAndPermitDeterministicRetry()
    {
        var handle = new ControlledJsReference();
        var createAttempts = 0;
        var module = new ControlledJsReference((identifier, _) =>
        {
            identifier.Should().Be("createGraph");
            createAttempts++;
            return createAttempts == 1
                ? ValueTask.FromException<object?>(new JSException("initialization failed"))
                : ValueTask.FromResult<object?>(handle);
        });
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        await using var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);

        var failed = await session.RenderAsync(default, new { }, "same-graph", new object());
        var retried = await session.RenderAsync(default, new { }, "same-graph", new object());

        failed.Should().Be(ModuleDependencyGraphRenderOutcome.Failed);
        retried.Should().Be(ModuleDependencyGraphRenderOutcome.Rendered);
        createAttempts.Should().Be(2);
        runtime.ImportCalls.Should().Be(1);
    }

    [Fact]
    public async Task DisposeAsync_WhenCircuitClosesDuringReferenceRelease_ShouldStopWaitingForAnAcknowledgement()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new ControlledJsReference(dispose: () =>
        {
            started.SetResult();
            return new ValueTask(pending.Task);
        });
        var module = CreateModule(handle);
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);
        await session.RenderAsync(default, new { }, "graph", new object());

        var disposal = session.DisposeAsync().AsTask();
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        disposal.IsCompleted.Should().BeFalse();
        await _browser.OnCircuitClosedAsync(null!, CancellationToken.None);
        await disposal.WaitAsync(TestContext.Current.CancellationToken);
        pending.SetResult();

        handle.DisposeCalls.Should().Be(1);
        module.DisposeCalls.Should().Be(0);
    }

    [Fact]
    public async Task DisposeAsync_WhenReferenceReleaseIsCancelledOnALiveCircuit_ShouldSurfaceCancellation()
    {
        var handle = new ControlledJsReference(dispose: () => ValueTask.FromCanceled(new CancellationToken(true)));
        var module = CreateModule(handle);
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var session = new ModuleDependencyGraphInteropSession(runtime, GRAPH_MODULE_PATH, _browser);
        await session.RenderAsync(default, new { }, "graph", new object());

        Func<Task> dispose = () => session.DisposeAsync().AsTask();
        await dispose.Should().ThrowAsync<OperationCanceledException>();

        module.DisposeCalls.Should().Be(1);
    }

    private static ControlledJsReference CreateModule(
        IJSObjectReference handle,
        Func<ValueTask>? dispose = null) => new(
        (identifier, arguments) =>
        {
            identifier.Should().Be("createGraph");
            arguments.Should().HaveCount(3);
            arguments![2].Should().NotBeNull();
            return ValueTask.FromResult<object?>(handle);
        },
        dispose);

}

internal sealed class ControlledJsRuntime(
    Func<ValueTask<IJSObjectReference>> import,
    string resolver = "import") : IJSRuntime
{
    public static ControlledJsRuntime ForDocument(Func<ValueTask<IJSObjectReference>> import) =>
        new(import, "MoHost.module");

    public int ImportCalls { get; private set; }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public async ValueTask<TValue> InvokeAsync<TValue>(
        string identifier,
        CancellationToken cancellationToken,
        object?[]? args)
    {
        identifier.Should().Be(resolver);
        ImportCalls++;
        return (TValue)(object)await import();
    }
}

internal sealed class ControlledJsReference(
    Func<string, object?[]?, ValueTask<object?>>? invoke = null,
    Func<ValueTask>? dispose = null) : IJSObjectReference, IJSRuntime
{
    public List<string> InvocationIdentifiers { get; } = [];
    public int DisposeCalls { get; private set; }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public async ValueTask<TValue> InvokeAsync<TValue>(
        string identifier,
        CancellationToken cancellationToken,
        object?[]? args)
    {
        InvocationIdentifiers.Add(identifier);
        var result = invoke is null ? null : await invoke(identifier, args);
        return result is null ? default! : (TValue)result;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCalls++;
        return dispose?.Invoke() ?? ValueTask.CompletedTask;
    }
}
