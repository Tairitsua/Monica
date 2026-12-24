using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core.ApplicationRoles;
using Monica.Repository.Persistence.Services;

namespace Monica.Repository.Outbox.Services;

internal interface IOutboxStore
{
    string StoreName { get; }
    IOutboxStorage Storage { get; }
    OutboxRoleAdmission Admission { get; }
}

/// <summary>Claims and acknowledges messages through the physical Outbox bound to this context and its role.</summary>
public sealed class OutboxDispatcher<TDbContext> : IOutboxStore where TDbContext : RepositoryDbContext<TDbContext>
{
    private readonly IOutboxStorage _storage;
    private readonly OutboxRoleAdmission _admission;

    internal OutboxDispatcher(IOutboxStorage storage, OutboxRoleAdmission admission)
    {
        _storage = storage;
        _admission = admission;
    }

    /// <summary>Creates a dispatcher using the supplied context as its physical store.</summary>
    public OutboxDispatcher(IServiceScopeFactory scopes, TimeProvider time, OutboxRegistration<TDbContext> registration,
        ILogger<OutboxDispatcher<TDbContext>> logger, IDbContextFactory<TDbContext> contextFactory,
        IMeterFactory? meterFactory = null, IRoleHealthStateProvider? roleHealth = null)
        : this(new OutboxStorage<TDbContext>(scopes, time, registration.Options, logger, contextFactory,
            meterFactory), registration.RoleAdmission ?? new OutboxRoleAdmission<TDbContext>(roleHealth)) { }

    string IOutboxStore.StoreName => typeof(TDbContext).Name;
    IOutboxStorage IOutboxStore.Storage => _storage;
    OutboxRoleAdmission IOutboxStore.Admission => _admission;

    /// <summary>
    /// Runs one bounded pass, claiming only available delivery slots. Failed attempts count toward the limit.
    /// The result counts successful acknowledgments. Distributed messages on the same route within a claim
    /// can share a bounded batch. Local deliveries and providers without batch support keep independent scopes.
    /// Delivery remains at least once.
    /// </summary>
    /// <remarks>
    /// Must run outside an ambient transaction: claims must commit before any external delivery starts.
    /// All passes share this dispatcher's capacity. A timed-out send retains its slot and scope until it actually
    /// finishes; a pass returns without claiming more messages when all slots are occupied. Accepted messages use
    /// bounded EF conditional updates; a native bulk-insert provider is not required for acknowledgment.
    /// </remarks>
    public async Task<int> DrainAsync(int maximumMessages = 100, CancellationToken cancellationToken = default)
        => (await _storage.DrainAsync(_admission, maximumMessages, cancellationToken)).Delivered;

    /// <summary>
    /// Deletes acknowledged rows beyond retention in independently committed, bounded SQL batches.
    /// Stops after a partial batch or when the cleanup time budget is exhausted between statements.
    /// Pending rows are never deleted. Cancellation and database failures propagate to the caller;
    /// batches already committed remain deleted.
    /// </summary>
    /// <remarks>PostgreSQL and GaussDB skip rows locked by other cleanup passes.</remarks>
    public Task<int> CleanupAsync(CancellationToken cancellationToken = default)
        => _storage.CleanupAsync(_admission, cancellationToken);
}
