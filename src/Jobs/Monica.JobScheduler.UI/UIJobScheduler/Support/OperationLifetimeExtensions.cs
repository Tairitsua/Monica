using Monica.UI.Hosting;

namespace Monica.JobScheduler.UI.UIJobScheduler.Support;

internal static class OperationLifetimeExtensions
{
    internal static Func<Task>[] SnapshotHandlers(this OperationLifetime lifetime, Func<Task>? changed)
    {
        Func<Task>[] handlers = [];
        lifetime.TryApply(() => handlers = changed?.GetInvocationList().Cast<Func<Task>>().ToArray() ?? []);
        return handlers;
    }
}
