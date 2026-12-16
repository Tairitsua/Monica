using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>One local root and its optional callback target. The DOM observer owns browser-side retirement.</summary>
internal sealed class BrowserBinding : IAsyncDisposable
{
    internal static string NewId() => $"mo-{Guid.NewGuid():N}";

    private IDisposable? _receiver;
    private IJSObjectReference? _module;
    private Task _connecting = Task.CompletedTask;
    public bool Retired { get; private set; }

    public Task AttachAsync(IJSRuntime js, string file, string id, IDisposable? receiver = null)
    {
        _receiver = receiver;
        return _connecting = ConnectAsync(js, file, id);
    }

    private async Task ConnectAsync(IJSRuntime js, string file, string id)
    {
        try
        {
            _module = await js.InvokeAsync<IJSObjectReference>("import", $"./_content/Monica.UI.Primitives/{file}.js");
            if (!Retired) await _module.InvokeVoidAsync("mount", id, _receiver);
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (Retired) { }
    }

    public async ValueTask DisposeAsync()
    {
        Retired = true;
        try { await _connecting; }
        finally
        {
            _receiver?.Dispose();
            if (_module is not null)
            {
                try { await _module.DisposeAsync(); }
                catch (JSDisconnectedException) { }
                catch (OperationCanceledException) { }
            }
        }
    }
}
