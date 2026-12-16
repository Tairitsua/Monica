using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>
/// Owns one lazily imported module for DOM-only effects on the Blazor renderer dispatcher.
/// </summary>
/// <param name="runtime">The component's interactive JavaScript runtime.</param>
/// <param name="path">The module URL, relative to the document base or resolved through the host asset manifest.</param>
/// <param name="circuitClosed">
/// Optional signal of permanent circuit closure. Leave it live during temporary transport loss
/// and component retirement. Without it, reference release uses the runtime's normal timeout.
/// </param>
/// <param name="resolver">The document's JavaScript module resolver. Defaults to dynamic import.</param>
/// <remarks>
/// Await each call from its originating lifecycle method or event handler. Calls can overlap.
/// Browser code owns element cleanup and must ignore detached roots. Use a separate lifetime for
/// requests, writes, callbacks or other operations requiring a result or a drain before release.
/// </remarks>
public sealed class MoElementModule(
    IJSRuntime runtime,
    string path,
    CancellationToken circuitClosed = default,
    string resolver = "import")
    : IAsyncDisposable
{
    private Task? _import;
    private IJSObjectReference? _module;
    private bool _retired;

    private bool IsRetired => _retired || circuitClosed.IsCancellationRequested;

    /// <summary>
    /// Runs an element effect with the runtime's normal timeout. Skips retired calls and ignores
    /// disconnects. Live cancellations and script errors remain visible to the original caller.
    /// </summary>
    public async Task InvokeVoidAsync(string identifier, params object?[] args)
    {
        if (IsRetired) return;
        await (_import ??= ImportAsync());
        if (IsRetired || _module is not { } module) return;
        try
        {
            await module.InvokeVoidAsync(identifier, args);
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (IsRetired) { }
    }

    private async Task ImportAsync()
    {
        IJSObjectReference module;
        try
        {
            module = await runtime.InvokeAsync<IJSObjectReference>(resolver, path);
        }
        catch (JSDisconnectedException) { return; }
        catch (OperationCanceledException) when (IsRetired) { return; }

        if (IsRetired)
            await ReleaseAsync(module);
        else
            _module = module;
    }

    /// <summary>
    /// Stops admitting calls without draining in-flight effects. Releases an acquired reference
    /// until the browser replies or the circuit closes. The importer releases a late reference.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        _retired = true;
        if (_module is not { } module) return ValueTask.CompletedTask;
        _module = null;
        return ReleaseAsync(module);
    }

    private async ValueTask ReleaseAsync(IJSObjectReference module)
    {
        if (circuitClosed.IsCancellationRequested) return;
        try
        {
            await module.DisposeAsync().AsTask().WaitAsync(circuitClosed);
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (circuitClosed.IsCancellationRequested) { }
    }
}
