using Monica.EventBus.Models;

namespace Monica.Repository.Outbox.Services;

/// <summary>One reader per automatic delivery loop. A commit only hints that another scan may find work.</summary>
internal sealed class OutboxDeliverySignal(EventSubscriptionScope? scope)
{
    private TaskCompletionSource? _pending;
    internal EventSubscriptionScope? Scope { get; } = scope;

    // Arm before querying. A commit during the scan must interrupt the following idle wait.
    internal Task Arm()
    {
        var pending = Volatile.Read(ref _pending);
        if (pending is null || pending.Task.IsCompleted)
        {
            pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pending, pending);
        }
        return pending.Task;
    }

    internal void Notify() => Volatile.Read(ref _pending)?.TrySetResult();
}
