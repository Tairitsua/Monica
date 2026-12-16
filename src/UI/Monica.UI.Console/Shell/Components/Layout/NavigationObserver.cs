using Microsoft.JSInterop;
using Monica.UI.Hosting;

namespace Monica.UI.Shell.Components.Layout;

/// <summary>
/// Serializes an observer's creation, updates and final callback drain. The Shell document has
/// already loaded the factories. Only the observer and its callback belong to this component.
/// </summary>
internal abstract class NavigationObserver<T>(
    IJSRuntime jsRuntime,
    T target,
    UIBrowserLifetime lifetime) : IAsyncDisposable where T : class
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _disposeSync = new();
    private IJSObjectReference? _observer;
    private DotNetObjectReference<T>? _callback;
    private Task? _disposal;
    private volatile bool _disposed;

    protected bool Connected => _observer is not null;

    protected async Task SerializeAsync(Func<ValueTask> operation)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_disposed && !lifetime.Closed.IsCancellationRequested)
                await operation();
        }
        catch (JSDisconnectedException)
        {
            // An outgoing document can close before the browser replies.
        }
        catch (OperationCanceledException) when (lifetime.Closed.IsCancellationRequested)
        {
            // Permanent circuit retirement ends calls that can no longer receive a reply.
        }
        finally
        {
            _gate.Release();
        }
    }

    protected async ValueTask ConnectAsync(string factory, params object?[] arguments)
    {
        using var call = lifetime.StartCall();
        var callback = DotNetObjectReference.Create(target);
        try
        {
            _observer = await jsRuntime.InvokeAsync<IJSObjectReference>(
                factory, call.Token, [.. arguments, callback]);
            _callback = callback;
        }
        catch
        {
            callback.Dispose();
            throw;
        }
    }

    protected async ValueTask SendAsync(string method, params object?[] arguments)
    {
        using var call = lifetime.StartCall();
        await _observer!.InvokeVoidAsync(method, call.Token, arguments);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            _disposed = true;
            return new(_disposal ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_observer is null || lifetime.Closed.IsCancellationRequested)
                return;

            // Stop producing events and drain callbacks before releasing the .NET target.
            try
            {
                await SendAsync("dispose");
            }
            catch (JSException) { }
            catch (JSDisconnectedException) { }
            catch (OperationCanceledException) { }
            finally
            {
                try { await _observer.DisposeAsync().AsTask().WaitAsync(lifetime.Closed); }
                catch (JSException) { }
                catch (JSDisconnectedException) { }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            _callback?.Dispose();
            _callback = null;
            _observer = null;
            _gate.Release();
        }
    }
}
