using System.Reflection;
using AwesomeAssertions;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.Components;
using Monica.ServiceDiscovery.UI.UIServiceDiscovery.Workbench;
using Monica.UI.Hosting;
using Monica.UI.Shell.Support;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.Interop;

public sealed class GraphVisualizationLifetimeTests
{
    public static TheoryData<Type> GraphTypes => new()
    {
        typeof(BuildingBlockGraphCanvas),
        typeof(DiscoveryDependencyGraph)
    };

    [Theory]
    [MemberData(nameof(GraphTypes))]
    public async Task Disposal_cancels_waiting_commands_without_disposing_admission_primitives(Type graphType)
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var graph = CreateGraph(graphType);
        var controller = new ControlledGraphController(blockCommand: true);
        AttachController(graph, controller, lifetime);

        var activeCommand = InvokeGraphAsync(graph, "blocked-command");
        await WaitForStartAsync(controller.CommandStarted, activeCommand);

        var waitingCommands = Enumerable.Range(0, 16)
            .Select(index => InvokeGraphAsync(graph, $"waiting-command-{index}"))
            .ToArray();
        await Task.Yield();

        var disposal = graph.DisposeAsync().AsTask();
        var lifetimeCancellation = GetField<CancellationTokenSource>(graph, "_lifetimeCancellation");
        await WaitUntilAsync(
            () => lifetimeCancellation.IsCancellationRequested,
            TestContext.Current.CancellationToken);

        controller.ReleaseCommand();

        Func<Task> completeAll = () => Task.WhenAll(waitingCommands.Prepend(activeCommand).Append(disposal));
        await completeAll.Should().NotThrowAsync();
        controller.InvocationIdentifiers.Should().Equal("blocked-command", graphType == typeof(BuildingBlockGraphCanvas) ? "stopNotifications" : "dispose");
        controller.DisposeCalls.Should().Be(1);

        var interopGate = GetField<SemaphoreSlim>(graph, "_interopGate");
        Func<Task> reacquireGate = async () =>
        {
            await interopGate.WaitAsync(TestContext.Current.CancellationToken);
            interopGate.Release();
        };
        await reacquireGate.Should().NotThrowAsync();
        lifetimeCancellation.Token.IsCancellationRequested.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(GraphTypes))]
    public async Task Disposal_stops_browser_callbacks_before_releasing_the_DotNet_reference(Type graphType)
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var graph = CreateGraph(graphType);
        var controller = new ControlledGraphController(blockDispose: true);
        var callbackReference = CreateCallbackReference(graphType, graph);
        AttachController(graph, controller, lifetime);
        AttachReceiver(graph, callbackReference);

        var disposal = graph.DisposeAsync().AsTask();
        await WaitForStartAsync(controller.DisposeStarted, disposal);

        ReadCallbackTarget(callbackReference).Should().BeSameAs(graph);
        controller.ReleaseDispose();
        await disposal;

        Action readDisposedReference = () => ReadCallbackTarget(callbackReference);
        readDisposedReference.Should().Throw<TargetInvocationException>()
            .Where(exception => exception.InnerException is ObjectDisposedException);
        controller.DisposeCalls.Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(GraphTypes))]
    public async Task Closed_circuit_releases_the_callback_without_contacting_the_browser(Type graphType)
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var graph = CreateGraph(graphType);
        var controller = new ControlledGraphController();
        var receiver = CreateCallbackReference(graphType, graph);
        AttachController(graph, controller, lifetime);
        AttachReceiver(graph, receiver);

        await InvokeGraphAsync(graph, "paint");
        await lifetime.OnCircuitClosedAsync(null!, CancellationToken.None);
        await graph.DisposeAsync();

        controller.InvocationIdentifiers.Should().Equal("paint");
        controller.DisposeCalls.Should().Be(0);
        Assert.IsType<ObjectDisposedException>(
            Assert.Throws<TargetInvocationException>(() => ReadCallbackTarget(receiver)).InnerException);
    }

    private static void AttachReceiver(IAsyncDisposable graph, object receiver) =>
        SetField(graph, graph is BuildingBlockGraphCanvas ? "_receiver" : "_dotNetReference", receiver);

    private static void AttachController(IAsyncDisposable graph, IJSObjectReference controller, UIBrowserLifetime lifetime)
    {
        if (graph is BuildingBlockGraphCanvas canvas)
        {
            var runtime = Substitute.For<IJSRuntime>();
            runtime.InvokeAsync<IJSObjectReference>("import", Arg.Any<CancellationToken>(), Arg.Any<object?[]>())
                .Returns(controller);
            typeof(BuildingBlockGraphCanvas).GetProperty("BrowserLifetime", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(canvas, lifetime);
            SetField(canvas, "_module", new JsModuleSession(runtime, "./graph.js", lifetime));
            SetField(canvas, "_connected", true);
            return;
        }

        typeof(DiscoveryDependencyGraph).GetProperty("Browser", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(graph, lifetime);
        SetField(graph, "_graphController", controller);
    }

    private static IAsyncDisposable CreateGraph(Type graphType) =>
        (IAsyncDisposable)(Activator.CreateInstance(graphType)
            ?? throw new InvalidOperationException($"Could not create {graphType.FullName}."));

    private static Task InvokeGraphAsync(IAsyncDisposable graph, string identifier)
    {
        var method = graph.GetType().GetMethod(
            "InvokeGraphAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("InvokeGraphAsync was not found.");

        return (Task)(method.Invoke(graph, [identifier, Array.Empty<object?>()])
            ?? throw new InvalidOperationException("InvokeGraphAsync returned no task."));
    }

    private static object CreateCallbackReference(Type graphType, object graph)
    {
        var create = typeof(DotNetObjectReference)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == nameof(DotNetObjectReference.Create) && method.IsGenericMethodDefinition)
            .MakeGenericMethod(graphType);

        return create.Invoke(null, [graph])
            ?? throw new InvalidOperationException("Could not create the callback reference.");
    }

    private static object ReadCallbackTarget(object callbackReference)
    {
        var value = callbackReference.GetType().GetProperty(nameof(DotNetObjectReference<object>.Value))
            ?? throw new InvalidOperationException("Callback reference value was not found.");

        return value.GetValue(callbackReference)
            ?? throw new InvalidOperationException("Callback reference value was null.");
    }

    private static void SetField(object target, string fieldName, object value)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{fieldName} was not found on {target.GetType().FullName}.");
        field.SetValue(target, value);
    }

    private static TField GetField<TField>(object target, string fieldName)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{fieldName} was not found on {target.GetType().FullName}.");
        return (TField)(field.GetValue(target)
            ?? throw new InvalidOperationException($"{fieldName} was null."));
    }

    private static async Task WaitForStartAsync(Task started, Task operation)
    {
        // Surface early faults from the component instead of waiting for an unreachable browser signal.
        var first = await Task.WhenAny(started, operation)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await first;
        Assert.Same(started, first);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private sealed class ControlledGraphController(
        bool blockCommand = false,
        bool blockDispose = false) : IJSObjectReference
    {
        private readonly TaskCompletionSource _commandStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _commandRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposeStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposeRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task CommandStarted => _commandStarted.Task;
        internal Task DisposeStarted => _disposeStarted.Task;
        internal List<string> InvocationIdentifiers { get; } = [];
        internal int DisposeCalls { get; private set; }

        internal void ReleaseCommand() => _commandRelease.TrySetResult();
        internal void ReleaseDispose() => _disposeRelease.TrySetResult();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            InvocationIdentifiers.Add(identifier);

            if (identifier == "blocked-command")
            {
                _commandStarted.TrySetResult();
                if (blockCommand)
                {
                    await _commandRelease.Task;
                }
            }
            else if (identifier is "dispose" or "stopNotifications")
            {
                _disposeStarted.TrySetResult();
                if (blockDispose)
                {
                    await _disposeRelease.Task;
                }
            }

            return default!;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }
}
