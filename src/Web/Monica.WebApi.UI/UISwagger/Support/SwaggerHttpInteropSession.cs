using Monica.UI.Shell.Support;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Support;

/// <summary>Releases late imports at the caller and drains admitted HTTP operations before releasing a live session.</summary>
internal sealed class SwaggerHttpInteropSession(
    IJSRuntime runtime, string modulePath, CancellationToken circuitClosed = default) : IAsyncDisposable
{
    private IJSObjectReference? _session;
    private readonly HashSet<Task> _active = [];
    private readonly object _sync = new();
    private Task<IJSObjectReference>? _initialization;
    private Task? _retirement;
    private volatile bool _disposed;

    private static readonly JsonSerializerOptions JSON_OPTIONS = new(JsonSerializerDefaults.Web);

    private async Task<IJSObjectReference> OpenAsync()
    {
        await using var module = await runtime.InvokeAsync<IJSObjectReference>(JsModuleSession.DocumentResolver, modulePath);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var session = await module.InvokeAsync<IJSObjectReference>("createSession");
        lock (_sync)
        {
            if (!_disposed) return _session = session;
        }

        // No request, subscription or response can exist before the session has been published.
        await session.DisposeAsync();
        throw new ObjectDisposedException(nameof(SwaggerHttpInteropSession));
    }

    public Task<T> InvokeAsync<T>(string method, params object?[] args) =>
        Admit(async session => await session.InvokeAsync<T>(method, args));

    public Task InvokeVoidAsync(string method, params object?[] args) =>
        Admit(async session => { await session.InvokeVoidAsync(method, args); return true; });

    public Task<SwaggerHttpResult> ExecuteAsync(string requestId, SwaggerHttpRequest request,
        IReadOnlyDictionary<string, ElementReference> fileInputs) => Admit(async session =>
    {
        // Streaming the inline JSON evidence avoids the circuit's ordinary SignalR message size limit.
        await using var result = await session.InvokeAsync<IJSStreamReference>("executeRequest", requestId, request, fileInputs);
        await using var stream = await result.OpenReadStreamAsync(maxAllowedSize: (long)request.MaxInlineResponseBytes * 8 + 262_144);
        return await JsonSerializer.DeserializeAsync<SwaggerHttpResult>(stream, JSON_OPTIONS) ?? new SwaggerHttpResult();
    });

    private Task<T> Admit<T>(Func<IJSObjectReference, Task<T>> operation)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var task = Run(operation);
            _active.Add(task);
            _ = task.ContinueWith(_ => { lock (_sync) _active.Remove(task); }, TaskScheduler.Default);
            return task;
        }
    }

    private async Task<T> Run<T>(Func<IJSObjectReference, Task<T>> operation)
    {
        var session = await (_initialization ??= OpenAsync());
        ObjectDisposedException.ThrowIf(_disposed, this);
        return await operation(session);
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _disposed = true;
            return new ValueTask(_retirement ??= _session is null
                ? Task.CompletedTask
                : CloseAsync(_session, _active.ToArray()));
        }
    }

    private async Task CloseAsync(IJSObjectReference session, Task[] admitted)
    {
        if (circuitClosed.IsCancellationRequested) return;
        try
        {
            try { await session.InvokeVoidAsync("releaseAll").AsTask().WaitAsync(circuitClosed); }
            finally
            {
                // Each caller owns its result, including failures. This wait only protects the browser handle.
                await Task.WhenAll(admitted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (!circuitClosed.IsCancellationRequested)
                    await session.DisposeAsync().AsTask().WaitAsync(circuitClosed);
            }
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (circuitClosed.IsCancellationRequested)
        {
            // The browser owns request and blob cleanup on detach. A closed circuit cannot acknowledge it.
        }
    }
}
