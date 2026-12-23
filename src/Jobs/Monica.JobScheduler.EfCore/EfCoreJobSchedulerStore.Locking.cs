using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Monica.JobScheduler.EfCore.Entities;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models;
using System.Runtime.CompilerServices;

namespace Monica.JobScheduler.EfCore;

public sealed partial class EfCoreJobSchedulerStore
{
    // Eligibility hints use the start of their own statement, allowing an indexed time boundary without another
    // round trip. Mutations still sample clock_timestamp() after acquiring their authoritative row locks.
    private const string DATABASE_STATEMENT_TICKS_SQL =
        "(CAST(EXTRACT(EPOCH FROM statement_timestamp()) * 10000000 AS bigint) + 621355968000000000)";

    private const string DATABASE_CLOCK_TICKS_SQL =
        "(CAST(EXTRACT(EPOCH FROM clock_timestamp()) * 10000000 AS bigint) + 621355968000000000)";

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetClaimableOwnersAsync(string schedulerScopeKey,
        IReadOnlyCollection<string> ownerKeys, CancellationToken cancellationToken = default)
    {
        if (ownerKeys.Count == 0) return Task.FromResult<IReadOnlyList<string>>([]);
        var owners = ownerKeys.ToArray();
        return ReadAsync<IReadOnlyList<string>>(async (db, token) =>
        {
            if (!UsesNativeRowLocks(db))
            {
                var ticks = ToTicks(await GetUtcNowAsync(db, token));
                return await db.Definitions.Where(job => job.SchedulerScopeKey == schedulerScopeKey
                    && owners.Contains(job.OwnerKey) && job.IsPresent
                    && db.Executions.Any(e => e.SchedulerScopeKey == job.SchedulerScopeKey && e.OwnerKey == job.OwnerKey
                        && e.JobKey == job.JobKey && e.State == JobExecutionState.Queued && e.AvailableAtUtcTicks <= ticks)
                    && db.Executions.Count(e => e.SchedulerScopeKey == job.SchedulerScopeKey && e.OwnerKey == job.OwnerKey
                        && e.JobKey == job.JobKey && e.State == JobExecutionState.Running) < job.MaxConcurrency)
                    .Select(job => job.OwnerKey).Distinct().ToListAsync(token);
            }

            // Let the queue index rule out the entire scope before probing each local definition.
            var sql = $$"""
                SELECT DISTINCT g."OwnerKey" AS "Value" FROM {{TableSql<JobDefinitionEntity>(db)}} g
                WHERE g."SchedulerScopeKey" = {0} AND g."OwnerKey" = ANY ({1})
                    AND EXISTS (SELECT 1 FROM {{TableSql<JobExecutionEntity>(db)}} q
                        WHERE q."SchedulerScopeKey" = {0} AND q."State" = 'Queued')
                    AND {{HasCapacitySql(db)}}
                """;
            return await db.Database.SqlQueryRaw<string>(sql, schedulerScopeKey, owners).ToListAsync(token);
        }, cancellationToken);
    }

    private static string HasCapacitySql(JobSchedulerDbContext db)
    {
        var table = TableSql<JobExecutionEntity>(db);
        // CASE counts runners only for jobs with ready work.
        // Keep a bounded per-job probe even before table statistics catch up to a burst. PostgreSQL uses the
        // queue index in availability order. For Gauss, ordering would sort every matching row before LIMIT.
        var first = db.Database.ProviderName!.Contains("Gauss", StringComparison.OrdinalIgnoreCase)
            ? "OFFSET 0"
            : """ORDER BY e."AvailableAtUtcTicks" LIMIT 1 OFFSET 0""";
        return $"""
            g."IsPresent" AND CASE WHEN EXISTS (
                SELECT 1 FROM {table} e WHERE e."SchedulerScopeKey" = g."SchedulerScopeKey"
                    AND e."OwnerKey" = g."OwnerKey" AND e."JobKey" = g."JobKey" AND e."State" = 'Queued'
                    AND e."AvailableAtUtcTicks" <= {DATABASE_STATEMENT_TICKS_SQL} {first})
                THEN (SELECT COUNT(*) FROM {table} r WHERE r."SchedulerScopeKey" = g."SchedulerScopeKey"
                    AND r."OwnerKey" = g."OwnerKey" AND r."JobKey" = g."JobKey"
                    AND r."State" = 'Running') < g."MaxConcurrency"
                ELSE FALSE END
            """;
    }

    private async Task<JobDefinitionEntity?> LockClaimJobAsync(
        JobSchedulerDbContext context, JobClaimRequest request, string afterJob, IReadOnlySet<string> visited,
        CancellationToken token)
    {
        var keys = request.JobKeys.Where(key => !visited.Contains(key)).ToArray();
        if (keys.Length == 0)
        {
            return null;
        }
        if (!UsesNativeRowLocks(context))
        {
            var ticks = ToTicks(await GetUtcNowAsync(context, token));
            return await context.Definitions
                .Where(job => job.SchedulerScopeKey == request.SchedulerScopeKey && job.OwnerKey == request.OwnerKey
                               && keys.Contains(job.JobKey) && job.IsPresent && context.Executions.Count(r =>
                    r.SchedulerScopeKey == job.SchedulerScopeKey && r.OwnerKey == job.OwnerKey &&
                    r.JobKey == job.JobKey && r.State == JobExecutionState.Running) < job.MaxConcurrency
                               && context.Executions.Any(row => row.SchedulerScopeKey == job.SchedulerScopeKey
                                   && row.OwnerKey == job.OwnerKey && row.JobKey == job.JobKey
                                   && row.State == JobExecutionState.Queued && row.AvailableAtUtcTicks <= ticks))
                .OrderBy(job => string.Compare(job.JobKey, afterJob) > 0 ? 0 : 1).ThenBy(job => job.JobKey)
                .FirstOrDefaultAsync(token);
        }

        // Values, including job keys, are parameters. Eligibility and physical-lock skipping precede LIMIT;
        // sixty-four saturated or locked jobs therefore cannot hide the next runnable job.
        var sql = $$"""
            SELECT g.* FROM {{TableSql<JobDefinitionEntity>(context)}} g
            WHERE g."SchedulerScopeKey" = {0} AND g."OwnerKey" = {1} AND g."JobKey" = ANY ({2})
                AND {{HasCapacitySql(context)}}
            ORDER BY CASE WHEN g."JobKey" > {3} THEN 0 ELSE 1 END, g."JobKey"
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """;
        var jobs = context.Definitions.FromSqlRaw(sql, request.SchedulerScopeKey, request.OwnerKey, keys, afterJob);
        return (await jobs.ToListAsync(token)).SingleOrDefault();
    }

    private async Task<List<JobExecutionEntity>> LockQueuedAsync(JobSchedulerDbContext context,
        JobDefinitionEntity job, JobClaimRequest request, int limit, CancellationToken token)
    {
        // Filter immutable contracts before LIMIT. Old work must remain claimable by compatible replicas
        // without hiding newer compatible work behind a queue head from a different deployment.
        if (!UsesNativeRowLocks(context))
        {
            var now = ToTicks(await GetUtcNowAsync(context, token));
            var running = await context.Executions.CountAsync(row => row.SchedulerScopeKey == job.SchedulerScopeKey
                && row.OwnerKey == job.OwnerKey && row.JobKey == job.JobKey && row.State == JobExecutionState.Running, token);
            var available = Math.Min(limit, job.MaxConcurrency - running);
            if (available <= 0) return [];
            return await context.Executions.Where(row => row.SchedulerScopeKey == job.SchedulerScopeKey
                    && row.OwnerKey == job.OwnerKey && row.JobKey == job.JobKey
                    && row.State == JobExecutionState.Queued && row.AvailableAtUtcTicks <= now)
                .OrderBy(row => row.AvailableAtUtcTicks).ThenBy(row => row.CreatedAtUtcTicks).ThenBy(row => row.InstanceId)
                .AsAsyncEnumerable()
                .Where(row => request.Accepts(Deserialize<JobExecutionTemplate>(row.TemplateJson)))
                .Take(available).ToListAsync(token);
        }

        var parameters = new List<object> { job.SchedulerScopeKey, job.OwnerKey, job.JobKey, limit, job.MaxConcurrency };
        var filter = "";
        if (request.LocalJobs is { } local)
        {
            if (!local.TryGetValue(job.JobKey, out var declaration)) return [];
            if (declaration.JobType == JobType.Recurring)
                filter = " AND \"Origin\" <> 'Triggered'";
            else if (declaration.JobArgsKey is null)
                filter = " AND \"Origin\" = 'Triggered' AND \"JobArgs\" IS NULL";
            else
            {
                filter = " AND \"Origin\" = 'Triggered' AND (CAST(\"TemplateJson\" AS json) ->> 'jobArgsKey') = {5}";
                parameters.Add(declaration.JobArgsKey);
            }
        }
        // The preceding job lock serializes claims. This second READ COMMITTED statement sees every earlier
        // claim committed before we obtained that lock, even when the initial hint saw an empty slot.
        var table = TableSql<JobExecutionEntity>(context);
        var sql = $$"""
            SELECT * FROM {{table}}
            WHERE "SchedulerScopeKey" = {0} AND "OwnerKey" = {1} AND "JobKey" = {2}
                AND "State" = 'Queued' AND "AvailableAtUtcTicks" <= {{DATABASE_STATEMENT_TICKS_SQL}}{{filter}}
            ORDER BY "AvailableAtUtcTicks", "CreatedAtUtcTicks", "InstanceId"
            LIMIT (SELECT GREATEST(0, LEAST({3}, {4} - COUNT(*))) FROM {{table}}
                WHERE "SchedulerScopeKey" = {0} AND "OwnerKey" = {1}
                    AND "JobKey" = {2} AND "State" = 'Running')
            FOR UPDATE SKIP LOCKED
            """;
        return await context.Executions.FromSqlRaw(sql, parameters.ToArray()).ToListAsync(token);
    }

    private static bool UsesNativeRowLocks(JobSchedulerDbContext context) =>
        context.Database.ProviderName is { } provider
        && (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            || provider.Contains("Gauss", StringComparison.OrdinalIgnoreCase));

    // Identifiers come only from the active EF model and are delimited by its provider; values remain parameters.
    private static string TableSql<TEntity>(JobSchedulerDbContext context)
    {
        var entity = context.Model.FindEntityType(typeof(TEntity))
                     ?? throw new InvalidOperationException($"Scheduler entity '{typeof(TEntity).Name}' is not mapped.");
        return context.GetService<ISqlGenerationHelper>().DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
    }

    private static async Task<JobDefinitionEntity?> LockJobAsync(
        JobSchedulerDbContext context, string scope, string owner, string job,
        CancellationToken token, bool skipLocked)
    {
        if (!UsesNativeRowLocks(context))
        {
            return await context.Definitions.SingleOrDefaultAsync(
                row => row.SchedulerScopeKey == scope && row.OwnerKey == owner && row.JobKey == job, token);
        }

        // Raw row locking is deliberately confined to PostgreSQL and the verified Vastbase/Gauss provider.
        // Capacity counts always include locked running rows. Contended background work may retry on the next scan.
        var sql = "SELECT * FROM " + TableSql<JobDefinitionEntity>(context)
                  + " WHERE \"SchedulerScopeKey\" = {0} AND \"OwnerKey\" = {1} AND \"JobKey\" = {2} FOR UPDATE" + (skipLocked ? " SKIP LOCKED" : "");
        var query = context.Definitions.FromSqlRaw(sql, scope, owner, job);
        return (await query.ToListAsync(token)).SingleOrDefault();
    }

    private async Task<bool> HasExpiredLeasesAsync(JobSchedulerDbContext context, string scope, CancellationToken token)
    {
        if (!UsesNativeRowLocks(context))
        {
            var now = ToTicks(await GetUtcNowAsync(context, token));
            return await context.Executions.AnyAsync(row => row.SchedulerScopeKey == scope
                && row.State == JobExecutionState.Running && row.LeaseExpiresAtUtcTicks <= now, token);
        }

        var sql = $$"""
            SELECT EXISTS (SELECT 1 FROM {{TableSql<JobExecutionEntity>(context)}}
                WHERE "SchedulerScopeKey" = {0} AND "State" = 'Running'
                    AND "LeaseExpiresAtUtcTicks" <= {{DATABASE_STATEMENT_TICKS_SQL}}) AS "Value"
            """;
        return await context.Database.SqlQueryRaw<bool>(sql, scope).SingleAsync(token);
    }

    private async Task<List<JobExecutionEntity>> LockExpiredLeasesAsync(
        JobSchedulerDbContext context, ExpiredLeaseRecoveryRequest request, CancellationToken token)
    {
        if (!UsesNativeRowLocks(context))
        {
            var now = ToTicks(await GetUtcNowAsync(context, token));
            return await context.Executions.Where(row => row.SchedulerScopeKey == request.SchedulerScopeKey
                    && row.State == JobExecutionState.Running && row.LeaseExpiresAtUtcTicks <= now)
                .OrderBy(row => row.LeaseExpiresAtUtcTicks).ThenBy(row => row.InstanceId)
                .Take(request.MaxCount).ToListAsync(token);
        }

        // Limit the rows actually locked. Contention on the oldest lease must not hide later expirations.
        var sql = $$"""
            SELECT * FROM {{TableSql<JobExecutionEntity>(context)}}
            WHERE "SchedulerScopeKey" = {0} AND "State" = 'Running'
                AND "LeaseExpiresAtUtcTicks" <= {{DATABASE_STATEMENT_TICKS_SQL}}
            ORDER BY "LeaseExpiresAtUtcTicks", "InstanceId" LIMIT {1} FOR UPDATE SKIP LOCKED
            """;
        return await context.Executions.FromSqlRaw(sql, request.SchedulerScopeKey, request.MaxCount).ToListAsync(token);
    }

    private static async Task<JobExecutionEntity?> LockExecutionAsync(
        JobSchedulerDbContext context, string scope, string instance, CancellationToken token)
    {
        if (!UsesNativeRowLocks(context))
        {
            return await context.Executions.SingleOrDefaultAsync(
                row => row.SchedulerScopeKey == scope && row.InstanceId == instance, token);
        }

        var sql = "SELECT * FROM " + TableSql<JobExecutionEntity>(context)
                  + " WHERE \"SchedulerScopeKey\" = {0} AND \"InstanceId\" = {1} FOR UPDATE";
        return (await context.Executions.FromSqlRaw(sql, scope, instance)
            .ToListAsync(token)).SingleOrDefault();
    }

    private Task<TResult> WriteJobAsync<TResult>(string scope, string owner, string job,
        Func<JobSchedulerDbContext, JobDefinitionEntity?, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken,
        bool skipLocked = false, [CallerMemberName] string operationName = "") =>
        WriteAsync(async (context, token) =>
        {
            var definition = await LockJobAsync(context, scope, owner, job, token, skipLocked);
            return await operation(context, definition, token);
        }, cancellationToken, operationName);

    private Task<TResult> WriteExecutionAsync<TResult>(string scope, string instance,
        Func<JobSchedulerDbContext, JobExecutionEntity?, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken,
        [CallerMemberName] string operationName = "") =>
        WriteAsync(async (context, token) =>
        {
            var execution = await LockExecutionAsync(context, scope, instance, token);
            return await operation(context, execution, token);
        }, cancellationToken, operationName);
}
