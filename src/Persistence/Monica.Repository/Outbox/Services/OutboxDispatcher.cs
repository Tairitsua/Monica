using Monica.Repository.Persistence.Services;

namespace Monica.Repository.Outbox.Services;

internal interface IOutboxStore
{
    string StoreName { get; }
    IOutboxStorage Storage { get; }
}

/// <summary>Claims and acknowledges messages through the physical Outbox bound to this context.</summary>
public sealed class OutboxDispatcher<TDbContext> : IOutboxStore where TDbContext : RepositoryDbContext<TDbContext>
{
    private readonly IOutboxStorage _storage;

    internal OutboxDispatcher(IOutboxStorage storage)
    {
        _storage = storage;
    }

    string IOutboxStore.StoreName => typeof(TDbContext).Name;
    IOutboxStorage IOutboxStore.Storage => _storage;

    /// <summary>
    /// Runs one bounded pass, claiming only available delivery slots. Failed attempts count toward the limit.
    /// The result counts successful acknowledgments. Messages on the same route within a claim
    /// can share a bounded batch. Providers without batch support keep independent scopes.
    /// Delivery remains at least once.
    /// A full pass with unconfirmed rows resumes beyond its last claim across calls on this store.
    /// A fixed tail bounds the sweep so new arrivals cannot indefinitely postpone earlier retries.
    /// </summary>
    /// <remarks>
    /// Must run outside an ambient transaction: claims must commit before any external delivery starts.
    /// All passes share this dispatcher's capacity. A timed-out send retains its slot and scope until it actually
    /// finishes; a pass returns without claiming more messages when all slots are occupied. Accepted messages use
    /// bounded EF conditional updates; a native bulk-insert provider is not required for acknowledgment.
    /// </remarks>
    public async Task<int> DrainAsync(int maximumMessages = 100, CancellationToken cancellationToken = default)
        => (await _storage.DrainAsync(maximumMessages, cancellationToken)).Delivered;

    /// <summary>
    /// Deletes expired acknowledged messages and, when configured, expired Inbox receipts in bounded SQL batches.
    /// Returns the total number of deleted rows across both tables.
    /// Stops after a partial batch or when the cleanup time budget is exhausted between statements.
    /// Pending rows are never deleted. Cancellation and database failures propagate to the caller;
    /// batches already committed remain deleted.
    /// </summary>
    /// <remarks>PostgreSQL and GaussDB skip rows locked by other cleanup passes.</remarks>
    public Task<int> CleanupAsync(CancellationToken cancellationToken = default)
        => _storage.CleanupAsync(cancellationToken);
}
