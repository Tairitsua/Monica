using Monica.Locker.Abstractions;
using Monica.Locker.Models;

namespace Monica.Locker.Providers.InProcess;

/// <summary>
/// Provides process-local locking using pooled, keyed semaphores.
/// </summary>
public sealed class InProcessLockProvider : ILockProvider
{
    private const int MAX_POOLED_ENTRIES = 20;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, LockEntry> _entries = new(StringComparer.Ordinal);
    private readonly Stack<LockEntry> _pool = new(MAX_POOLED_ENTRIES);

    /// <inheritdoc />
    public LockProviderInfo Info => new(LockProviderKind.InProcess);

    internal int ActiveKeyCount
    {
        get
        {
            lock (_sync) return _entries.Count;
        }
    }

    /// <inheritdoc />
    public async Task<IDistributedLockHandle?> TryAcquireAsync(
        string normalizedKey,
        LockAcquisitionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var waitTimeout = options.WaitTimeout ?? TimeSpan.FromMinutes(2);
        LockEntry entry;
        lock (_sync)
        {
            if (!_entries.TryGetValue(normalizedKey, out entry!))
            {
                entry = _pool.TryPop(out var rented) ? rented : new LockEntry();
                _entries.Add(normalizedKey, entry);
            }
            entry.RefCount++;
        }

        bool acquired;
        try
        {
            acquired = await entry.Semaphore.WaitAsync(waitTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ReleaseReference(normalizedKey, entry);
            throw;
        }

        if (!acquired)
        {
            ReleaseReference(normalizedKey, entry);
            return null;
        }

        return new InProcessLockHandle(this, normalizedKey, entry);
    }

    internal void ReleaseLock(string key, LockEntry entry)
    {
        entry.Semaphore.Release();
        ReleaseReference(key, entry);
    }

    private void ReleaseReference(string key, LockEntry entry)
    {
        SemaphoreSlim? semaphoreToDispose = null;
        lock (_sync)
        {
            // Holders and pending waiters each own a reference. Only the last one can recycle the entry.
            if (--entry.RefCount == 0)
            {
                _entries.Remove(key);
                if (_pool.Count < MAX_POOLED_ENTRIES)
                    _pool.Push(entry);
                else
                    semaphoreToDispose = entry.Semaphore;
            }
        }
        semaphoreToDispose?.Dispose();
    }

    internal sealed class LockEntry
    {
        internal SemaphoreSlim Semaphore { get; } = new(1, 1);
        internal int RefCount;
    }
}
