using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Configuration.UI.Support;

internal static class OperationLifetimeExtensions
{
    /// <summary>Retains a dialog decision and waits for registered cleanup, including reentrant retirement.</summary>
    /// <remarks>
    /// The actual result is returned even after retirement. A caller must reject late UI adoption, but can reconcile
    /// a completed persistence outcome against its captured drafts. A cancelled dialog result is never a saved result.
    /// </remarks>
    internal static Task<MoDialogOutcome?> ShowDialogAsync(
        this OperationLifetime lifetime,
        Func<MoDialogSession> open) => lifetime.RunAsync(async token =>
    {
        await using var session = new ConfigurationDialogSession(open, token);
        return await session.OpenAsync();
    });
}

/// <summary>Joins one dialog decision and its registered business cleanup.</summary>
/// <remarks>
/// Duplicate opens share the result. Retiring the owner cancels even a reentrant opening, but a decision
/// already accepted is retained for reconciliation. Callers separately reject adoption into retired UI.
/// No renderer or component reference is required to retire a session.
/// </remarks>
internal sealed class ConfigurationDialogSession(
    Func<MoDialogSession> open, CancellationToken ownerToken = default) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private TaskCompletionSource<MoDialogOutcome?>? _opening;
    private TaskCompletionSource? _retirement;
    private TaskCompletionSource? _closing;
    private MoDialogSession? _dialog;

    internal Task<MoDialogOutcome?> OpenAsync()
    {
        TaskCompletionSource<MoDialogOutcome?> completion;
        lock (_gate)
        {
            if (_opening is not null) return _opening.Task;
            if (_retirement is not null) return Task.FromResult<MoDialogOutcome?>(null);
            _opening = completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = CompleteOpenAsync(completion);
        return completion.Task;
    }

    private async Task CompleteOpenAsync(TaskCompletionSource<MoDialogOutcome?> completion)
    {
        using var registration = ownerToken.Register(() => { _ = DisposeAsync(); });
        try
        {
            ownerToken.ThrowIfCancellationRequested();
            var dialog = open();
            TaskCompletionSource? closeLate = null;
            lock (_gate)
            {
                _dialog = dialog;
                if (_retirement is not null) closeLate = ReserveClose();
            }
            if (closeLate is not null) Close(dialog, closeLate);
            var outcome = await dialog.Completion;
            Task close;
            lock (_gate)
            {
                _dialog = null;
                close = _closing?.Task ?? Task.CompletedTask;
            }

            var drain = Task.WhenAll(close, dialog.Retirement);
            try { await drain; }
            catch when (drain.Exception is { InnerExceptions.Count: > 1 } failures) { throw failures; }
            completion.TrySetResult(outcome);
        }
        catch (OperationCanceledException exception) when
            (ownerToken.IsCancellationRequested && exception.CancellationToken == ownerToken)
        {
            completion.TrySetCanceled(ownerToken);
        }
        catch (OperationCanceledException exception)
        {
            completion.TrySetException(new InvalidOperationException("Configuration dialog cancelled outside its owner lifetime.", exception));
        }
        catch (Exception exception) { completion.TrySetException(exception); }
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        Task? opening;
        MoDialogSession? dialog;
        TaskCompletionSource? closing = null;
        lock (_gate)
        {
            if (_retirement is not null) return new(_retirement.Task);
            _retirement = completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            opening = _opening?.Task;
            dialog = _dialog;
            if (dialog is not null) closing = ReserveClose();
        }

        if (dialog is not null) Close(dialog, closing!);
        _ = CompleteRetirementAsync(opening, completion);
        return new(completion.Task);
    }

    // Reserve before Cancel. A synchronous close subscriber may reenter disposal or fail after the decision.
    private TaskCompletionSource ReserveClose() =>
        _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Close(MoDialogSession dialog, TaskCompletionSource closing)
    {
        try
        {
            dialog.Cancel();
            closing.TrySetResult();
        }
        catch (Exception exception) { closing.TrySetException(exception); }
    }

    private async Task CompleteRetirementAsync(Task? opening, TaskCompletionSource completion)
    {
        try { if (opening is not null) await opening; }
        catch (OperationCanceledException) when (ownerToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            completion.TrySetException(new AggregateException("Configuration dialog retirement failed.", exception));
            return;
        }
        completion.TrySetResult();
    }
}
