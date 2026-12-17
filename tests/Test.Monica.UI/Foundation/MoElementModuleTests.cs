using AwesomeAssertions;
using Microsoft.JSInterop;
using Monica.UI.Primitives;
using Test.Monica.UI.UIModuleSystem;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoElementModuleTests
{
    [Fact]
    public async Task Disposal_leaves_the_pending_import_observed_and_releases_a_late_reference_without_attaching()
    {
        var completion = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ControlledJsRuntime(() => new(completion.Task));
        var owner = new MoElementModule(runtime, "./probe.js");
        var module = new ControlledJsReference();

        var attachment = owner.InvokeVoidAsync("attach");
        var update = owner.InvokeVoidAsync("update");
        await owner.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        completion.SetResult(module);
        await Task.WhenAll(attachment, update);

        runtime.ImportCalls.Should().Be(1);
        module.DisposeCalls.Should().Be(1);
        module.InvocationIdentifiers.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_retired_attaches_ignore_a_cancelled_round_trip(bool retired)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new ControlledJsReference(async (_, _) => { await completion.Task; return null; });
        var runtime = new ControlledJsRuntime(() => ValueTask.FromResult<IJSObjectReference>(module));
        var owner = new MoElementModule(runtime, "./probe.js");

        var attachment = owner.InvokeVoidAsync("attach");
        if (retired) await owner.DisposeAsync();
        completion.SetCanceled(TestContext.Current.CancellationToken);

        if (retired) await attachment;
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attachment);
        await owner.DisposeAsync();
        module.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_retired_import_still_reports_a_real_script_failure()
    {
        var completion = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ControlledJsRuntime(() => new(completion.Task));
        var owner = new MoElementModule(runtime, "./probe.js");

        var attachment = owner.InvokeVoidAsync("attach");
        await owner.DisposeAsync();
        completion.SetException(new JSException("Syntax error"));

        await Assert.ThrowsAsync<JSException>(() => attachment);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Only_permanent_closure_ends_a_pending_reference_release(bool lateImport, bool close)
    {
        using var closed = new CancellationTokenSource();
        var imported = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new ControlledJsReference(dispose: () =>
        {
            started.SetResult();
            return new(reply.Task);
        });
        var owner = new MoElementModule(new ControlledJsRuntime(() => new(imported.Task)), "./probe.js", closed.Token);
        if (!lateImport) imported.SetResult(module);

        var attachment = owner.InvokeVoidAsync("attach");
        if (!lateImport) await attachment;
        var disposal = owner.DisposeAsync().AsTask();
        if (lateImport)
        {
            await disposal;
            imported.SetResult(module);
        }

        var pending = Task.WhenAll(attachment, disposal);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        pending.IsCompleted.Should().BeFalse();
        if (close)
        {
            await closed.CancelAsync();
            await pending.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            reply.SetCanceled(TestContext.Current.CancellationToken);
        }
        else
        {
            reply.SetCanceled(TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }

        await owner.DisposeAsync();
        module.DisposeCalls.Should().Be(1);
        module.InvocationIdentifiers.Should().HaveCount(lateImport ? 0 : 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_closed_circuit_is_never_asked_to_release_a_reference(bool lateImport)
    {
        using var closed = new CancellationTokenSource();
        var imported = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new ControlledJsReference();
        var owner = new MoElementModule(new ControlledJsRuntime(() => new(imported.Task)), "./probe.js", closed.Token);
        if (!lateImport) imported.SetResult(module);

        var attachment = owner.InvokeVoidAsync("attach");
        if (!lateImport) await attachment;
        await closed.CancelAsync();
        await owner.InvokeVoidAsync("update");
        await owner.DisposeAsync();
        if (lateImport) imported.SetResult(module);
        await attachment;

        module.DisposeCalls.Should().Be(0);
        module.InvocationIdentifiers.Should().HaveCount(lateImport ? 0 : 1);
    }
}
