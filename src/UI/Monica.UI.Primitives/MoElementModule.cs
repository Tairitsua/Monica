using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>
/// Owns one lazily imported module for DOM-only effects on the Blazor renderer dispatcher.
/// </summary>
/// <param name="runtime">The component's interactive JavaScript runtime.</param>
/// <param name="path">The module URL, relative to the document base or resolved through the host asset manifest.</param>
/// <remarks>
/// Await each call from its originating lifecycle method or event handler. Calls can overlap.
/// Browser code owns element cleanup and must ignore detached roots. Use a separate lifetime for
/// requests, writes, callbacks or other operations requiring a result or a drain before release.
/// </remarks>
public sealed class MoElementModule(IJSRuntime runtime, string path) : IAsyncDisposable
{
    private Task? _import;
    private IJSObjectReference? _module;
    private bool _retired;

    /// <summary>
    /// Runs an element effect with the runtime's normal timeout. Skips retired calls and ignores
    /// disconnects. Live cancellations and script errors remain visible to the original caller.
    /// </summary>
    public async Task InvokeVoidAsync(string identifier, params object?[] args)
    {
        if (_retired) return;
        try
        {
            await (_import ??= ImportAsync());
            if (_module is { } module)
                await module.InvokeVoidAsync(identifier, args);
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (_retired) { }
    }

    private async Task ImportAsync()
    {
        var module = await runtime.InvokeAsync<IJSObjectReference>("import", path);
        if (_retired)
            await module.DisposeAsync();
        else
            _module = module;
    }

    /// <summary>Stops admitting calls without waiting for a client reply. The importer releases a late reference.</summary>
    public async ValueTask DisposeAsync()
    {
        _retired = true;
        if (_module is not { } module) return;
        _module = null;
        try { await module.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
