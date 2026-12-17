using Microsoft.JSInterop;

namespace Monica.UI.Primitives;

/// <summary>One local root and its optional callback target. The DOM observer owns browser-side retirement.</summary>
internal sealed class BrowserBinding : IAsyncDisposable
{
    internal static string NewId() => $"mo-{Guid.NewGuid():N}";

    private IDisposable? _receiver;
    private IJSObjectReference? _module;
    private CancellationTokenSource? _attaching;
    private Task _connecting = Task.CompletedTask;
    public bool Retired { get; private set; }

    public Task AttachAsync(
        IJSRuntime js,
        string file,
        string id,
        IDisposable? receiver = null,
        string resolver = "import")
    {
        _receiver = receiver;
        return _connecting = ConnectAsync(js, file, id, resolver);
    }

    private async Task ConnectAsync(IJSRuntime js, string file, string id, string resolver)
    {
        // A connection can drop after rendering the root but before import or mount replies.
        // Only retry setup. The browser installs handlers once per live element.
        var timeout = TimeSpan.FromSeconds(4);
        while (!Retired)
        {
            using var attempt = new CancellationTokenSource(timeout);
            _attaching = attempt;
            try
            {
                _module ??= await js.InvokeAsync<IJSObjectReference>(resolver, attempt.Token,
                    $"./_content/Monica.UI.Primitives/{file}.js");
                if (!Retired) await _module.InvokeVoidAsync("mount", attempt.Token, id, _receiver);
                return;
            }
            catch (JSDisconnectedException) { return; }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested)
            {
                timeout = TimeSpan.FromSeconds(15);
            }
            finally
            {
                _attaching = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Retired = true;
        _attaching?.Cancel();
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
