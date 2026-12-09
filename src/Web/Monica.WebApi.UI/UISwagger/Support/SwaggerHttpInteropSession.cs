using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Shell.Support;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Support;

/// <summary>Owns one browser request session and drains in-flight requests before releasing the module.</summary>
internal sealed class SwaggerHttpInteropSession(IJSRuntime runtime) : IAsyncDisposable
{
    private readonly JsModuleSession _module = new(runtime, "./_content/Monica.WebApi.UI/UISwagger/swagger-workbench.js");
    private readonly HashSet<Task> _active = [];
    private readonly object _sync = new();
    private Task<IJSObjectReference>? _initialization;
    private Task? _retirement;
    private bool _disposed;

    private static readonly JsonSerializerOptions JSON_OPTIONS = new(JsonSerializerDefaults.Web);

    private Task<IJSObjectReference> Initialize() => _initialization ??=
        _module.InvokeAsync<IJSObjectReference>("createSession").AsTask();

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
        var session = await Initialize();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return await operation(session);
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _disposed = true;
            return new ValueTask(_retirement ??= DisposeCoreAsync(_active.ToArray()));
        }
    }

    private async Task DisposeCoreAsync(Task[] admitted)
    {
        try
        {
            if (_initialization is { } initialization)
            {
                var session = await initialization;
                try { await session.InvokeVoidAsync("releaseAll"); }
                finally
                {
                    try { await Task.WhenAll(admitted); }
                    catch (Exception) when (_disposed) { /* callers observe their own admitted results */ }
                    await session.DisposeAsync();
                }
            }
        }
        catch (JSDisconnectedException) { }
        finally { await _module.DisposeAsync(); }
    }
}

