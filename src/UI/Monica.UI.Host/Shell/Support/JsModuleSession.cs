using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Monica.UI.Hosting;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Acquires a JavaScript module on first use and serializes every invocation with teardown.
/// </summary>
/// <remarks>
/// If component or service disposal wins a race with an import, the late reference is released
/// before the operation returns. Permanent circuit closure ends outstanding calls when a lifetime is supplied.
/// </remarks>
/// <param name="jsRuntime">The borrowed circuit runtime.</param>
/// <param name="modulePath">The URL to import, or a module key accepted by the document resolver.</param>
/// <param name="lifetime">Optional circuit lifetime. A permanently closed document cannot reply.</param>
/// <param name="resolver">Defaults to dynamic import. A document may supply a synchronous module resolver.</param>
public sealed class JsModuleSession(
    IJSRuntime jsRuntime,
    string modulePath,
    UIBrowserLifetime? lifetime = null,
    string resolver = "import") : IAsyncDisposable
{
    /// <summary>
    /// Resolves a document-relative URL through the import map and reuses its preloaded namespace when available.
    /// Requires <c>ImportMap</c>, <c>DocumentRecovery</c> and the Host startup scripts. To preload, render
    /// the matching <c>Assets</c> URL on a server-rendered module script marked <c>data-mo-module</c>.
    /// </summary>
    public const string DocumentResolver = "MoHost.module";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _disposeSync = new();
    private IJSObjectReference? _module;
    private Task? _disposeTask;
    private volatile bool _disposed;

    /// <summary>
    /// Invokes a JavaScript function from the owned module.
    /// </summary>
    public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, params object?[]? args)
    {
        await _gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var module = await GetOrImportModuleAsync();
            using var call = lifetime?.StartCall();
            return call is null
                ? await module.InvokeAsync<TValue>(identifier, args)
                : await module.InvokeAsync<TValue>(identifier, call.Token, args);
        }
        catch (OperationCanceledException) when (lifetime?.Closed.IsCancellationRequested == true)
        {
            throw new JSDisconnectedException("The UI circuit has closed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Invokes a JavaScript function that does not return a value.
    /// </summary>
    public async ValueTask InvokeVoidAsync(string identifier, params object?[]? args)
        => await InvokeAsync<IJSVoidResult>(identifier, args);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async ValueTask<IJSObjectReference> GetOrImportModuleAsync()
    {
        if (_module is not null)
        {
            return _module;
        }

        IJSObjectReference? importedModule = null;
        try
        {
            using var call = lifetime?.StartCall();
            importedModule = call is null
                ? await jsRuntime.InvokeAsync<IJSObjectReference>(resolver, modulePath)
                : await jsRuntime.InvokeAsync<IJSObjectReference>(resolver, call.Token, modulePath);
            ObjectDisposedException.ThrowIf(_disposed, this);
            var ownedModule = importedModule
                ?? throw new InvalidOperationException($"JavaScript module import returned no reference for '{modulePath}'.");
            _module = ownedModule;
            importedModule = null;
            return ownedModule;
        }
        finally
        {
            await DisposeReferenceAsync(importedModule);
        }
    }

    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        await _gate.WaitAsync();
        IJSObjectReference? module;
        try
        {
            module = _module;
            _module = null;
        }
        finally
        {
            _gate.Release();
        }

        await DisposeReferenceAsync(module);
    }

    private async ValueTask DisposeReferenceAsync(IJSObjectReference? reference)
    {
        if (reference is null || lifetime?.Closed.IsCancellationRequested == true)
        {
            return;
        }

        try
        {
            if (lifetime is null)
                await reference.DisposeAsync();
            else
                await reference.DisposeAsync().AsTask().WaitAsync(lifetime.Closed);
        }
        catch (JSDisconnectedException)
        {
            // The disconnected browser circuit already released its JavaScript references.
        }
        catch (JSException)
        {
            // A destroyed browser context cannot retain a usable module reference.
        }
        catch (OperationCanceledException) when (lifetime?.Closed.IsCancellationRequested == true)
        {
            // Circuit retirement can cancel reference release after all admitted users finish.
        }
    }
}
