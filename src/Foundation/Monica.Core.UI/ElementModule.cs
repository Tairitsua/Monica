using Microsoft.JSInterop;

namespace Monica.Core.UI;

/// <summary>
/// Owns a component's module reference on the renderer dispatcher. The element owns DOM cleanup.
/// Every call remains awaited by its originating lifecycle or event handler, with the normal JS timeout.
/// </summary>
internal sealed class ElementModule(IJSRuntime runtime, string path) : IAsyncDisposable
{
    private Task? _import;
    private IJSObjectReference? _module;
    private bool _retired;

    internal async Task InvokeVoidAsync(string identifier, params object?[] args)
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

    // Do not join an in-flight browser round trip from renderer disposal. The importing call
    // releases a late module itself, even when the component's DOM has already gone away.
    public async ValueTask DisposeAsync()
    {
        _retired = true;
        if (_module is not { } module) return;
        _module = null;
        try { await module.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
