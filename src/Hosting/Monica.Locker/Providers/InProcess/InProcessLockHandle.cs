using Monica.Locker.Abstractions;

namespace Monica.Locker.Providers.InProcess;

internal sealed class InProcessLockHandle(InProcessLockProvider provider, string key, InProcessLockProvider.LockEntry entry) : IDistributedLockHandle
{
    private int _released;

    // The process-local semaphore has no independent lease that can expire while its handle is held.
    public CancellationToken HandleLostToken => CancellationToken.None;

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
            provider.ReleaseLock(key, entry);
        return default;
    }
}
