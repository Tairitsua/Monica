using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Persistence.Services;

namespace Monica.Repository.Outbox.Services;

internal readonly record struct OutboxPass(int Claimed, int Delivered)
{
    internal bool ShouldContinue(int batchSize) => Claimed == batchSize && Delivered > 0;
}

internal interface IOutboxStorage
{
    RepositoryOutboxOptions Options { get; }
    OutboxDeliverySignal Signal { get; }
    Task<OutboxPass> DrainAsync(int maximumMessages, CancellationToken cancellationToken);
    Task<int> CleanupAsync(CancellationToken cancellationToken);
    Task<DateTime?> GetPendingHeadAsync(CancellationToken cancellationToken);
}

internal sealed partial class OutboxStorage<TDbContext>(IServiceScopeFactory scopes, TimeProvider time,
    RepositoryOutboxOptions options, OutboxDeliverySignal signal, ILogger<OutboxDispatcher<TDbContext>> logger,
    IDbContextFactory<TDbContext> contextFactory,
    IMeterFactory? meterFactory) : IOutboxStorage
    where TDbContext : RepositoryDbContext<TDbContext>
{
    public RepositoryOutboxOptions Options { get; } = options;
    public OutboxDeliverySignal Signal { get; } = signal;
    private bool _cleanInboxNext;
    private readonly Counter<long>? _claimed = meterFactory?.Create("Monica.Outbox").CreateCounter<long>("monica.outbox.claimed");
    private readonly Counter<long>? _delivered = meterFactory?.Create("Monica.Outbox").CreateCounter<long>("monica.outbox.delivered");

    public async Task<int> CleanupAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        var cutoff = now - Options.DeliveredRetention;
        var expired = db.Set<OutboxMessage>().Where(row => row.DeliveredAtUtc < cutoff);
        var size = Options.CleanupBatchSize;
        var keys = expired.OrderBy(row => row.DeliveredAtUtc).Select(row => row.Sequence).Take(size);
        var native = UsesNativeClaims(db);
        var outboxSql = native ? BuildCleanupSql<OutboxMessage>(db, nameof(OutboxMessage.DeliveredAtUtc),
            nameof(OutboxMessage.Sequence)) : null;
        var receiptCutoff = now - Options.InboxRetention;
        var inboxSql = native && receiptCutoff.HasValue
            ? BuildCleanupSql<InboxReceipt>(db, nameof(InboxReceipt.ReceivedAtUtc),
                nameof(InboxReceipt.Consumer), nameof(InboxReceipt.Source), nameof(InboxReceipt.MessageId))
            : null;
        var started = time.GetTimestamp();
        var deleted = 0;
        var moreOutbox = true;
        var moreInbox = receiptCutoff.HasValue;
        // Alternate even across passes when one statement uses the entire maintenance budget.
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count;
            if (moreInbox && (_cleanInboxNext || !moreOutbox))
            {
                count = inboxSql is null
                    ? await db.Set<InboxReceipt>().Where(row => row.ReceivedAtUtc < receiptCutoff)
                        .OrderBy(row => row.ReceivedAtUtc).Take(size).ExecuteDeleteAsync(cancellationToken)
                    : await db.Database.ExecuteSqlRawAsync(inboxSql, [receiptCutoff!.Value, size], cancellationToken);
                moreInbox = count == size;
                _cleanInboxNext = false;
            }
            else
            {
                count = outboxSql is null
                    ? await expired.Where(row => keys.Contains(row.Sequence)).ExecuteDeleteAsync(cancellationToken)
                    : await db.Database.ExecuteSqlRawAsync(outboxSql, [cutoff, size], cancellationToken);
                moreOutbox = count == size;
                _cleanInboxNext = moreInbox;
            }
            deleted += count;
        } while ((moreOutbox || moreInbox) && time.GetElapsedTime(started) < Options.CleanupTimeBudget);
        return deleted;
    }

    private static string BuildCleanupSql<TEntity>(TDbContext db, string timestamp, params string[] keys)
    {
        var mapping = new MessageTableSql<TEntity>(db);
        var columns = string.Join(", ", keys.Select(mapping.Column));
        var expired = mapping.Column(timestamp);
        return $$"""
            DELETE FROM {{mapping.Table}} WHERE ({{columns}}) IN (
                SELECT {{columns}} FROM {{mapping.Table}}
                WHERE {{expired}} < {0}
                ORDER BY {{expired}} LIMIT {1} FOR UPDATE SKIP LOCKED
            )
            """;
    }

    public async Task<DateTime?> GetPendingHeadAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Set<OutboxMessage>().Where(x => x.DeliveredAtUtc == null)
            .OrderBy(x => x.Sequence).Select(x => (DateTime?)x.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
    }
}
