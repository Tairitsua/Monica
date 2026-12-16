using Microsoft.JSInterop;
using Monica.WebApi.UI.UISwagger.Support;
using Test.Monica.UI.UIModuleSystem;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Services;

public sealed class SwaggerHttpInteropSessionTests
{
    [Fact]
    public async Task RetireDuringImport_ReleasesLateModuleWithoutCreatingABrowserSession()
    {
        var import = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new ControlledJsReference();
        var owner = new SwaggerHttpInteropSession(ControlledJsRuntime.ForDocument(() => new(import.Task)), "./workspace.js");

        var attach = owner.InvokeVoidAsync("attachWorkspaceHelpers");
        var retirement = owner.DisposeAsync().AsTask();
        var waitedForBrowser = !retirement.IsCompleted;
        import.SetResult(module);

        Assert.False(waitedForBrowser);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => attach);
        await retirement;
        Assert.Empty(module.InvocationIdentifiers);
        Assert.Equal(1, module.DisposeCalls);
    }

    [Fact]
    public async Task RetireDuringCreation_ReleasesLateHandleWithoutAdmittingAnOperation()
    {
        var creation = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ControlledJsReference();
        var module = new ControlledJsReference((_, _) => new(creation.Task));
        var owner = new SwaggerHttpInteropSession(
            ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module)), "./workspace.js");

        var attach = owner.InvokeVoidAsync("attachWorkspaceHelpers");
        var retirement = owner.DisposeAsync().AsTask();
        var waitedForBrowser = !retirement.IsCompleted;
        creation.SetResult(session);

        Assert.False(waitedForBrowser);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => attach);
        await retirement;
        Assert.Empty(session.InvocationIdentifiers);
        Assert.Equal(1, session.DisposeCalls);
        Assert.Equal(1, module.DisposeCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetireWhileReleasingHandle_OnlyPermanentCircuitClosureEndsTheWait(bool closed)
    {
        using var circuit = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ControlledJsReference(dispose: () => new(release.Task));
        var module = new ControlledJsReference((_, _) => ValueTask.FromResult<object?>(session));
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var owner = new SwaggerHttpInteropSession(runtime, "./workspace.js", circuit.Token);

        await owner.InvokeVoidAsync("attachWorkspaceHelpers");
        var drain = owner.DisposeAsync().AsTask();
        Assert.False(drain.IsCompleted);
        if (closed)
        {
            await circuit.CancelAsync();
            await drain.WaitAsync(TestContext.Current.CancellationToken);
            release.SetResult();
        }
        else
        {
            release.SetCanceled(TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drain);
        }
        Assert.Equal(["attachWorkspaceHelpers", "releaseAll"], session.InvocationIdentifiers);
        Assert.Equal(1, session.DisposeCalls);
    }

    [Fact]
    public async Task RetireWhenReleaseFails_DoesNotConcealAnActiveSessionError()
    {
        var session = new ControlledJsReference((method, _) => method == "releaseAll"
            ? ValueTask.FromException<object?>(new JSException("release failed"))
            : ValueTask.FromResult<object?>(null));
        var module = new ControlledJsReference((_, _) => ValueTask.FromResult<object?>(session));
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var owner = new SwaggerHttpInteropSession(runtime, "./workspace.js");

        await owner.InvokeVoidAsync("attachWorkspaceHelpers");
        await Assert.ThrowsAsync<JSException>(() => owner.DisposeAsync().AsTask());
        Assert.Equal(1, session.DisposeCalls);
    }

    [Fact]
    public async Task RetireDuringRequest_AbortsBrowserWorkBeforeDrainingAndReleasesOnlyOnce()
    {
        var response = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new ControlledJsReference((method, _) =>
            method == "execute" ? new ValueTask<object?>(response.Task) : ValueTask.FromResult<object?>(null));
        var module = new ControlledJsReference((_, _) => ValueTask.FromResult<object?>(session));
        var runtime = ControlledJsRuntime.ForDocument(() => ValueTask.FromResult<IJSObjectReference>(module));
        var owner = new SwaggerHttpInteropSession(runtime, "./workspace.js");

        var request = owner.InvokeAsync<string>("execute");
        var retirement = owner.DisposeAsync().AsTask();
        Assert.Equal(["execute", "releaseAll"], session.InvocationIdentifiers);
        Assert.False(retirement.IsCompleted);
        Assert.Equal(0, session.DisposeCalls);
        response.SetResult("aborted");

        Assert.Equal("aborted", await request);
        await retirement;
        await owner.DisposeAsync();
        Assert.Equal(1, session.DisposeCalls);
        Assert.Equal(1, module.DisposeCalls);
        Assert.Equal(1, runtime.ImportCalls);
    }
}
