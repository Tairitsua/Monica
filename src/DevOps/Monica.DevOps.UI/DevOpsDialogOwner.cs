using Microsoft.AspNetCore.Components;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.DevOps.UI;

/// <summary>
/// Owns one decision for a visit. Start retirement before joining callbacks that wait on this owner.
/// The Console owns the native element. Registered business work retires before a decision is adopted.
/// </summary>
internal sealed class DevOpsDialogOwner(MoDialogs dialogs) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private MoDialogSession? _active;
    private Task<MoDialogOutcome?>? _pending;
    private bool _retired;

    internal Task<MoDialogOutcome?> ShowAsync<T>(string title, Dictionary<string, object?> parameters,
        MoDialogOptions? options = null) where T : IComponent
    {
        TaskCompletionSource<MoDialogOutcome?> completion;
        lock (_gate)
        {
            if (_retired || _pending is not null) return Task.FromResult<MoDialogOutcome?>(null);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = completion.Task;
        }

        _ = CompleteAsync();
        return completion.Task;

        async Task CompleteAsync()
        {
            MoDialogOutcome? result = null;
            Exception? failure = null;
            try
            {
                // Opening can synchronously notify the outlet and re-enter retirement.
                var session = dialogs.Open<T>(title, parameters, options);
                bool retired;
                lock (_gate)
                {
                    _active = session;
                    retired = _retired;
                }
                if (retired) session.Cancel();
                result = await session.Completion;
                await session.Retirement;
            }
            catch (Exception exception) { failure = exception; }

            lock (_gate)
            {
                _active = null;
                if (!_retired) _pending = null;
                if (failure is null) completion.SetResult(_retired ? null : result);
                else completion.SetException(failure);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        MoDialogSession? session;
        Task pending;
        lock (_gate)
        {
            _retired = true;
            session = _active;
            pending = _pending ?? Task.CompletedTask;
        }
        session?.Cancel();
        return new(pending);
    }
}
