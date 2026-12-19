using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Hosting;
using Monica.UI.Shell.Support;

namespace Monica.AI.UI.UIChat.Support;

/// <summary>Owns one chat surface's resize controller and browser-wide reading-width preference.</summary>
internal sealed class ChatReadingWidthSession(IJSRuntime jsRuntime, IBrowserStorage storage) : IAsyncDisposable
{
    internal const string MODULE_ASSET = "_content/Monica.AI.UI/UIChat/Components/ChatContainer.razor.js";
    internal const string STORAGE_KEY = "ai:chat:reading-width";
    internal const int DEFAULT_WIDTH = 880;
    internal const int MIN_WIDTH = 560;
    internal const int MAX_WIDTH = 1480;
    private int _preferredWidth = DEFAULT_WIDTH;
    private IJSObjectReference? _module;
    private IJSObjectReference? _controller;
    private DotNetObjectReference<ChatReadingWidthSession>? _callback;
    private Task? _initialization;
    private Task? _disposal;
    private Task _save = Task.CompletedTask;
    private bool _disposed;

    internal Task InitializeAsync(ElementReference root) => _disposed ? Task.CompletedTask : _initialization ??= InitializeCoreAsync(root);

    private async Task InitializeCoreAsync(ElementReference root)
    {
        try
        {
            var width = await storage.GetAsync(STORAGE_KEY, DEFAULT_WIDTH);
            if (_disposed) return;
            // Imports create owned resources, so always observe them even when disposal starts meanwhile.
            _module = await jsRuntime.InvokeAsync<IJSObjectReference>(JsModuleSession.DocumentResolver, $"./{MODULE_ASSET}");
            if (_disposed) return;
            _preferredWidth = Math.Clamp(width, MIN_WIDTH, MAX_WIDTH);
            _callback = DotNetObjectReference.Create(this);
            _controller = await _module.InvokeAsync<IJSObjectReference>("createReadingWidth", root, _callback,
                _preferredWidth, MIN_WIDTH, MAX_WIDTH, DEFAULT_WIDTH);
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (_disposed) { }
    }

    /// <summary>Persists only completed user gestures; viewport clamping never changes the saved preference.</summary>
    [JSInvokable]
    public Task CommitWidthAsync(int width)
    {
        if (_disposed) return Task.CompletedTask;
        _preferredWidth = Math.Clamp(width, MIN_WIDTH, MAX_WIDTH);
        return _save = storage.SetAsync(STORAGE_KEY, _preferredWidth);
    }

    internal async Task<int> GetPreferredAsync()
    {
        if (_initialization is { } initialization) await initialization;
        if (_disposed || _controller is null) return _preferredWidth;
        try { return await _controller.InvokeAsync<int>("getPreferred"); }
        catch (JSDisconnectedException) { return _preferredWidth; }
        catch (OperationCanceledException) when (_disposed) { return _preferredWidth; }
    }

    internal async Task PreviewAsync(int? width)
    {
        if (_disposed || _controller is null) return;
        try { await _controller.InvokeVoidAsync("setPreview", width); }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (_disposed) { }
    }

    internal async Task ApplyPreferredAsync(int width)
    {
        if (_disposed || _controller is null) return;
        try { await _controller.InvokeVoidAsync("setPreferred", Math.Clamp(width, MIN_WIDTH, MAX_WIDTH)); }
        catch (JSDisconnectedException) { return; }
        catch (OperationCanceledException) when (_disposed) { return; }
        await CommitWidthAsync(width);
    }

    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        try
        {
            if (_initialization is not null) await _initialization;
            // Stop callback producers without touching rendered DOM, then drain the browser's queued callback.
            if (_controller is not null) await _controller.InvokeVoidAsync("shutdown");
            await _save;
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) { }
        finally
        {
            _callback?.Dispose();
            _callback = null;
            var controller = _controller;
            var module = _module;
            _controller = null;
            _module = null;
            await DisposeReferenceAsync(controller);
            await DisposeReferenceAsync(module);
        }
    }

    private static async ValueTask DisposeReferenceAsync(IJSObjectReference? reference)
    {
        if (reference is null) return;
        try { await reference.DisposeAsync(); }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) { }
    }
}
