using Monica.UI.Shell.Support;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.UI.Shell.Components.Layout;

/// <summary>Owns one launcher's admitted search callback or native dialog through its actual result and child retirement.</summary>
internal sealed class NavigationSearchSession(
    Func<MoDialogSession> showDialog,
    Func<Action, Task> dispatch,
    Action<NavigationSearchEntry> navigate) : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly List<Task> _ownedOperations = [];
    private TaskCompletionSource? _operation;
    private TaskCompletionSource? _request;
    private TaskCompletionSource? _retirement;
    private MoDialogSession? _dialog;
    private bool _retired;

    /// <summary>
    /// Acknowledges a built-in request after its native opening is captured, or a custom request after its callback
    /// completes. A still-owned dialog or child drain rejects reopening without extending that public acknowledgement.
    /// </summary>
    internal Task RequestAsync(Func<Task>? customSearch = null)
    {
        TaskCompletionSource completion;
        TaskCompletionSource request;
        lock (_sync)
        {
            if (_retired) return Task.CompletedTask;
            if (_operation is { Task.IsCompleted: false }) return _request!.Task;
            _ownedOperations.RemoveAll(static operation => operation.IsCompletedSuccessfully);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            request = customSearch is null
                ? new(TaskCreationOptions.RunContinuationsAsynchronously)
                : completion;
            _operation = completion;
            _request = request;
            _ownedOperations.Add(completion.Task);
        }

        _ = CompleteOperationAsync(customSearch, request, completion);
        return request.Task;
    }

    private async Task CompleteOperationAsync(
        Func<Task>? customSearch,
        TaskCompletionSource request,
        TaskCompletionSource completion)
    {
        try
        {
            if (customSearch is not null) await customSearch();
            else await RunDialogAsync(request);
            completion.TrySetResult();
            request.TrySetResult();
        }
        catch (OperationCanceledException exception)
        {
            completion.TrySetCanceled(exception.CancellationToken);
            request.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
            request.TrySetException(exception);
        }
    }

    private async Task RunDialogAsync(TaskCompletionSource request)
    {
        var dialog = showDialog();
        bool retired;
        lock (_sync)
        {
            _dialog = dialog;
            retired = _retired;
        }

        if (retired) dialog.Cancel();
        request.TrySetResult();
        MoDialogOutcome result;
        try
        {
            result = await dialog.Completion;
            await dialog.Retirement;
        }
        finally
        {
            lock (_sync) _dialog = null;
        }

        if (result is { Accepted: true, Value: NavigationSearchEntry entry })
        {
            await dispatch(() =>
            {
                lock (_sync)
                {
                    if (_retired) return;
                }
                navigate(entry);
            });
        }
    }

    /// <summary>Stops new requests and waits for any admitted callback, owned dialog or queued navigation.</summary>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        MoDialogSession? dialog;
        Task[] operations;
        lock (_sync)
        {
            if (_retirement is not null) return new ValueTask(_retirement.Task);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion;
            _retired = true;
            dialog = _dialog;
            operations = _ownedOperations.ToArray();
        }

        _ = CompleteRetirementAsync(dialog, operations, completion);
        return new ValueTask(completion.Task);
    }

    private static async Task CompleteRetirementAsync(MoDialogSession? dialog, Task[] operations, TaskCompletionSource completion)
    {
        try
        {
            dialog?.Cancel();
            await Task.WhenAll(operations);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception)
        {
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }
}
