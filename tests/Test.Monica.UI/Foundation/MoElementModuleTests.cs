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
}
