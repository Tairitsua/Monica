using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Monica.EventBus.Models;
using Monica.Repository.Outbox.Models;

namespace Monica.Repository.Outbox.Services;

internal sealed partial class OutboxStorage<TDbContext>
{
    private static readonly ConditionalWeakTable<IModel, string> CLAIM_SQL = new();
    private static readonly ConditionalWeakTable<IModel, string> SHARED_CLAIM_SQL = new();

    private async Task<List<OutboxMessage>> ClaimAsync(TDbContext db, long afterSequence, int count,
        string[]? eligibleTargets, EventSubscriptionScope? scope, CancellationToken cancellationToken)
    {
        var rows = db.Set<OutboxMessage>();
        var lease = Guid.NewGuid();
        if (UsesNativeClaims(db))
        {
            // One autocommitted statement locks only available rows and returns only the winning payloads.
            // Fully consume/dispose the reader before starting sends so the claim commit is confirmed.
            var sql = eligibleTargets is null ? CLAIM_SQL.GetValue(db.Model, _ => BuildClaimSql(db, false))
                : SHARED_CLAIM_SQL.GetValue(db.Model, _ => BuildClaimSql(db, true));
            object[] parameters = eligibleTargets is null
                ? [afterSequence, count, lease, Options.DeliveryLease.TotalMilliseconds, scope is null ? -1 : (int)scope]
                : [afterSequence, count, lease, Options.DeliveryLease.TotalMilliseconds, eligibleTargets];
            var claimed = await rows.FromSqlRaw(sql, parameters).AsNoTracking().ToListAsync(cancellationToken);
            claimed.Sort((left, right) => left.Sequence.CompareTo(right.Sequence));
            return claimed;
        }

        // Portable fallback retains conditional claims and fetches payloads only after winning ownership.
        var now = time.GetUtcNow().UtcDateTime;
        var eligible = eligibleTargets is null ? rows.Where(x => x.DeliveryTarget == null)
            : rows.Where(x => x.DeliveryTarget != null && eligibleTargets.Contains(x.DeliveryTarget));
        if (eligibleTargets is null && scope is not null) eligible = eligible.Where(x => x.Scope == scope);
        // A leased or backed-off predecessor still owns the head of its stream.
        var heads = eligible.Where(x => x.OutboxPosition == null || !rows.Any(prior =>
            prior.DeliveredAtUtc == null && prior.TransportKey == x.TransportKey &&
            (prior.OutboxPosition < x.OutboxPosition ||
             prior.OutboxPosition == x.OutboxPosition && prior.Sequence < x.Sequence)));
        var keys = await heads.Where(x => x.Sequence > afterSequence && x.DeliveredAtUtc == null
                && (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now)
                && (x.LeaseUntilUtc == null || x.LeaseUntilUtc <= now))
            .OrderBy(x => x.DeliveredAtUtc).ThenBy(x => x.Sequence).Select(x => x.Sequence).Take(count).ToListAsync(cancellationToken);
        if (keys.Count == 0) return [];
        now = time.GetUtcNow().UtcDateTime;
        // Repository timestamps may have whole-second precision. Round up so storage cannot shorten a claim.
        var expiryTicks = now.Add(Options.DeliveryLease).Ticks;
        var expiry = new DateTime(expiryTicks - expiryTicks % TimeSpan.TicksPerSecond + TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var selected = heads.Where(x => keys.Contains(x.Sequence));
        await selected.Where(x => x.DeliveredAtUtc == null
                && (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now)
                && (x.LeaseUntilUtc == null || x.LeaseUntilUtc <= now))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseId, lease)
                .SetProperty(x => x.LeaseUntilUtc, expiry)
                .SetProperty(x => x.Attempts, x => x.Attempts + 1), cancellationToken);
        return await selected.AsNoTracking().Where(x => x.LeaseId == lease)
            .OrderBy(x => x.Sequence).ToListAsync(cancellationToken);
    }

    private static bool UsesNativeClaims(TDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        return provider.Contains("Npgsql", StringComparison.Ordinal) || provider.Contains("Gauss", StringComparison.Ordinal);
    }

    private static string BuildClaimSql(TDbContext db, bool shared)
    {
        var entity = db.Model.FindEntityType(typeof(OutboxMessage))!;
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var sql = db.GetService<ISqlGenerationHelper>();
        string Column(string name) => sql.DelimitIdentifier(entity.FindProperty(name)!.GetColumnName(table)!);
        var name = sql.DelimitIdentifier(table.Name, table.Schema);
        var sequence = Column(nameof(OutboxMessage.Sequence));
        var delivered = Column(nameof(OutboxMessage.DeliveredAtUtc));
        var retry = Column(nameof(OutboxMessage.NextAttemptAtUtc));
        var position = Column(nameof(OutboxMessage.OutboxPosition));
        var key = Column(nameof(OutboxMessage.TransportKey));
        var until = Column(nameof(OutboxMessage.LeaseUntilUtc));
        var token = Column(nameof(OutboxMessage.LeaseId));
        var attempts = Column(nameof(OutboxMessage.Attempts));
        var capability = shared ? $"AND {Column(nameof(OutboxMessage.DeliveryTarget))} = ANY ({{4}})"
            : $"AND {Column(nameof(OutboxMessage.DeliveryTarget))} IS NULL AND ({{4}} < 0 OR {Column(nameof(OutboxMessage.Scope))} = {{4}})";
        // Including the constant-null delivery column in the order exposes the full index order to both planners.
        return $$"""
            WITH due AS (
                SELECT candidate.{{sequence}} FROM {{name}} AS candidate
                WHERE {{sequence}} > {0} AND {{delivered}} IS NULL
                  {{capability}}
                  AND (candidate.{{position}} IS NULL OR NOT EXISTS (
                      SELECT 1 FROM {{name}} AS predecessor
                      WHERE predecessor.{{delivered}} IS NULL AND predecessor.{{key}} = candidate.{{key}}
                        AND predecessor.{{position}} IS NOT NULL
                        AND (predecessor.{{position}}, predecessor.{{sequence}}) < (candidate.{{position}}, candidate.{{sequence}})
                  ))
                  AND ({{retry}} IS NULL OR {{retry}} <= (statement_timestamp() AT TIME ZONE 'UTC'))
                  AND ({{until}} IS NULL OR {{until}} <= (statement_timestamp() AT TIME ZONE 'UTC'))
                ORDER BY {{delivered}}, {{sequence}} LIMIT {1} FOR UPDATE SKIP LOCKED
            )
            UPDATE {{name}} AS message
            SET {{token}} = {2},
                {{until}} = date_trunc('second', (clock_timestamp() AT TIME ZONE 'UTC')
                    + CAST({3} AS double precision) * INTERVAL '1 millisecond') + INTERVAL '1 second',
                {{attempts}} = message.{{attempts}} + 1
            FROM due WHERE message.{{sequence}} = due.{{sequence}}
            RETURNING message.*
            """;
    }
}
