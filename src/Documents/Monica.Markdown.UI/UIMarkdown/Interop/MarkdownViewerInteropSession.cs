using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Monica.Markdown.Models;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Markdown;
using Monica.UI.Shell.Support;

namespace Monica.Markdown.UI.UIMarkdown.Interop;

/// <summary>
/// Owns the JavaScript references and callback producers for one rendered markdown viewer.
/// </summary>
internal sealed class MarkdownViewerInteropSession(
    IJSRuntime jsRuntime,
    UIBrowserLifetime browser,
    Func<string?, Task> hashChangedAsync,
    Func<double, double, Task>? viewportChangedAsync = null)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TaskCompletionSource _disposedCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IJSObjectReference? _module;
    private IJSObjectReference? _viewerSession;
    private DotNetObjectReference<MarkdownViewerInteropSession>? _callbackReference;
    private int _disposeRequested;
    private int _headingTrackerVersion;

    /// <summary>
    /// Imports the viewer module and creates the instance-scoped JavaScript session.
    /// </summary>
    /// <remarks>Initialization is idempotent; pane visibility belongs to the measured workspace state.</remarks>
    internal async Task InitializeAsync(ElementReference viewerRoot, string modulePath)
    {
        await _gate.WaitAsync();

        try
        {
            if (IsDisposeRequested)
            {
                return;
            }

            if (_viewerSession is not null)
            {
                return;
            }

            IJSObjectReference module;
            using (var call = browser.StartCall())
            {
                module = await jsRuntime.InvokeAsync<IJSObjectReference>(JsModuleSession.DocumentResolver, call.Token, modulePath);
            }

            DotNetObjectReference<MarkdownViewerInteropSession>? callbackReference = null;
            IJSObjectReference? viewerSession = null;
            var ownershipPublished = false;

            try
            {
                if (IsDisposeRequested)
                {
                    return;
                }

                callbackReference = DotNetObjectReference.Create(this);
                using var call = browser.StartCall();
                viewerSession = await module.InvokeAsync<IJSObjectReference>(
                    "createMarkdownViewerSession",
                    call.Token,
                    viewerRoot,
                    callbackReference);

                if (IsDisposeRequested)
                {
                    return;
                }

                _module = module;
                _viewerSession = viewerSession;
                _callbackReference = callbackReference;
                ownershipPublished = true;
            }
            finally
            {
                if (!ownershipPublished)
                {
                    try
                    {
                        if (viewerSession is not null)
                        {
                            await ShutdownAndDisposeViewerAsync(viewerSession);
                        }
                    }
                    finally
                    {
                        try
                        {
                            callbackReference?.Dispose();
                        }
                        finally
                        {
                            await DisposeReferenceAsync(module);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (browser.Closed.IsCancellationRequested)
        {
            // A permanently closed circuit cannot finish attaching a viewer.
        }
        catch (JSDisconnectedException)
        {
            return;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Retires heading notifications from the browser's previous tracker before the next render.
    /// </summary>
    internal void InvalidateHeadingTracker() => Interlocked.Increment(ref _headingTrackerVersion);

    /// <summary>
    /// Replaces the active-heading tracker for the current rendered document.
    /// </summary>
    internal Task RefreshHeadingTrackerAsync(
        IReadOnlyList<MoMarkdownHeading> headings,
        string? currentAnchorId)
    {
        var version = Volatile.Read(ref _headingTrackerVersion);
        return InvokeViewerVoidAsync("observeActiveHeading", headings, currentAnchorId, version);
    }

    /// <summary>
    /// Highlights a search result in the current rendered document.
    /// </summary>
    internal Task<bool> HighlightSearchHitAsync(MarkdownSearchLocator locator)
    {
        return InvokeViewerAsync(
            "highlightSearchHit",
            false,
            locator.AnchorId,
            locator.HeadingLevel,
            locator.MatchedText,
            locator.PrefixContext,
            locator.SuffixContext);
    }

    /// <summary>
    /// Removes the active search-result highlight when the viewer is still connected.
    /// </summary>
    internal Task ClearSearchHitAsync()
    {
        return InvokeViewerVoidAsync("clearSearchHit");
    }

    /// <summary>Reveals the current document heading only when JavaScript confirms the same rendered source.</summary>
    internal Task RevealDocumentHeadingAsync(string groupKey, string relativePath, string? culture) =>
        InvokeViewerVoidAsync("revealDocumentHeading", groupKey, relativePath, culture);

    /// <summary>
    /// Receives active-heading changes from this viewer's JavaScript session.
    /// </summary>
    [JSInvokable]
    public async Task OnHashChangedAsync(string? anchorId, int trackerVersion)
    {
        await _gate.WaitAsync();

        try
        {
            if (!IsDisposeRequested && trackerVersion == Volatile.Read(ref _headingTrackerVersion))
            {
                await hashChangedAsync(anchorId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Receives the rendered workspace's content-box dimensions from its owned observer.</summary>
    [JSInvokable]
    public async Task OnViewportChanged(double width, double height)
    {
        await _gate.WaitAsync();
        try
        {
            if (!IsDisposeRequested && viewportChangedAsync is not null)
                await viewportChangedAsync(width, height);
        }
        finally { _gate.Release(); }
    }

    internal Task RememberDialogOpenerAsync() => InvokeViewerVoidAsync("rememberDialogOpener");

    internal Task RestoreDialogOpenerAsync(string fallbackSelector) =>
        InvokeViewerVoidAsync("restoreDialogOpener", fallbackSelector);

    /// <summary>Returns the shell's reading viewport to the start of the workspace.</summary>
    internal Task ScrollToTopAsync() => InvokeViewerVoidAsync("scrollToTop");

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0)
        {
            await _disposedCompletion.Task;
            return;
        }

        try
        {
            await _gate.WaitAsync();

            IJSObjectReference? viewerSession;
            DotNetObjectReference<MarkdownViewerInteropSession>? callbackReference;
            IJSObjectReference? module;

            try
            {
                viewerSession = _viewerSession;
                callbackReference = _callbackReference;
                module = _module;

                _viewerSession = null;
                _callbackReference = null;
                _module = null;
            }
            finally
            {
                _gate.Release();
            }

            // Shutdown runs outside the gate so a JavaScript callback already queued before
            // disposal can enter, observe the disposal flag, and settle before shutdown returns.
            try
            {
                if (viewerSession is not null)
                {
                    await ShutdownAndDisposeViewerAsync(viewerSession);
                }
            }
            finally
            {
                try
                {
                    callbackReference?.Dispose();
                }
                finally
                {
                    if (module is not null)
                    {
                        await DisposeReferenceAsync(module);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _disposedCompletion.TrySetException(exception);
            throw;
        }
        _disposedCompletion.TrySetResult();
    }

    private bool IsDisposeRequested => Volatile.Read(ref _disposeRequested) != 0;

    private Task InvokeViewerVoidAsync(string identifier, params object?[] args) =>
        InvokeViewerAsync<IJSVoidResult?>(identifier, null, args);

    private async Task<T> InvokeViewerAsync<T>(string identifier, T fallback, params object?[] args)
    {
        await _gate.WaitAsync();
        try
        {
            if (IsDisposeRequested || _viewerSession is null)
            {
                return fallback;
            }

            using var call = browser.StartCall();
            return await _viewerSession.InvokeAsync<T>(identifier, call.Token, args);
        }
        catch (OperationCanceledException) when (browser.Closed.IsCancellationRequested)
        {
            return fallback;
        }
        catch (JSDisconnectedException)
        {
            return fallback;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ShutdownAndDisposeViewerAsync(IJSObjectReference viewerSession)
    {
        try
        {
            if (browser.Closed.IsCancellationRequested) return;
            using var call = browser.StartCall();
            await viewerSession.InvokeVoidAsync("shutdown", call.Token);
        }
        catch (OperationCanceledException) when (browser.Closed.IsCancellationRequested)
        {
            // A permanent disconnect cannot acknowledge browser-side shutdown.
        }
        catch (JSDisconnectedException)
        {
        }
        finally
        {
            await DisposeReferenceAsync(viewerSession);
        }
    }

    private async Task DisposeReferenceAsync(IJSObjectReference reference)
    {
        if (browser.Closed.IsCancellationRequested) return;
        try
        {
            await reference.DisposeAsync().AsTask().WaitAsync(browser.Closed);
        }
        catch (OperationCanceledException) when (browser.Closed.IsCancellationRequested)
        {
            // Reference release has no cancellation-token overload.
        }
        catch (JSDisconnectedException)
        {
        }
    }
}
