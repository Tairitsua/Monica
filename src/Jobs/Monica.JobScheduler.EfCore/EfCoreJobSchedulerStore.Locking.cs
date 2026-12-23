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

            var args = new List<object> { schedulerScopeKey };
            args.AddRange(owners);
            var list = string.Join(",", Enumerable.Range(1, owners.Length).Select(Placeholder));
            var sql = "SELECT DISTINCT g.\"OwnerKey\" AS \"Value\" FROM " + TableSql<JobDefinitionEntity>(db)
                + " g WHERE g.\"SchedulerScopeKey\" = {0} AND g.\"OwnerKey\" IN (" + list + ") AND " + HasCapacitySql(db);
            return await db.Database.SqlQueryRaw<string>(sql, args.ToArray()).ToListAsync(token);
        }, cancellationToken);
    }

    private static string HasCapacitySql(JobSchedulerDbContext db) =>
        "g.\"IsPresent\" AND EXISTS (SELECT 1 FROM " + TableSql<JobExecutionEntity>(db)
        + " e WHERE e.\"SchedulerScopeKey\" = g.\"SchedulerScopeKey\" AND e.\"OwnerKey\" = g.\"OwnerKey\""
        + " AND e.\"JobKey\" = g.\"JobKey\" AND e.\"State\" = 'Queued' AND e.\"AvailableAtUtcTicks\" <= "
        + DATABASE_STATEMENT_TICKS_SQL + ") AND (SELECT COUNT(*) FROM " + TableSql<JobExecutionEntity>(db)
        + " r WHERE r.\"SchedulerScopeKey\" = g.\"SchedulerScopeKey\" AND r.\"OwnerKey\" = g.\"OwnerKey\""
        + " AND r.\"JobKey\" = g.\"JobKey\" AND r.\"State\" = 'Running') < g.\"MaxConcurrency\"";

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
        var parameters = new List<object> { request.SchedulerScopeKey, request.OwnerKey, afterJob };
        var placeholders = new List<string>();
        foreach (var key in keys)
        {
            placeholders.Add("{" + parameters.Count + "}");
            parameters.Add(key);
        }
        var sql = "SELECT g.* FROM " + TableSql<JobDefinitionEntity>(context) + " g "
                  + "WHERE g.\"SchedulerScopeKey\" = {0} AND g.\"OwnerKey\" = {1} "
                  + "AND g.\"JobKey\" IN (" + string.Join(",", placeholders) + ") AND " + HasCapacitySql(context) + " "
                  + "ORDER BY CASE WHEN g.\"JobKey\" > {2} THEN 0 ELSE 1 END, g.\"JobKey\" LIMIT 1 FOR UPDATE SKIP LOCKED";
        return (await context.Definitions.FromSqlRaw(sql, parameters.ToArray()).ToListAsync(token)).SingleOrDefault();
    }

    private static async Task<List<JobExecutionEntity>> LockQueuedAsync(JobSchedulerDbContext context,
        JobDefinitionEntity job, JobClaimRequest request, long now, int limit, CancellationToken token)
    {
        // Filter immutable contracts before LIMIT. Old work must remain claimable by compatible replicas
        // without hiding newer compatible work behind a queue head from a different deployment.
        if (!UsesNativeRowLocks(context))
            return await context.Executions.Where(row => row.SchedulerScopeKey == job.SchedulerScopeKey
                    && row.OwnerKey == job.OwnerKey && row.JobKey == job.JobKey
                    && row.State == JobExecutionState.Queued && row.AvailableAtUtcTicks <= now)
                .OrderBy(row => row.AvailableAtUtcTicks).ThenBy(row => row.CreatedAtUtcTicks).ThenBy(row => row.InstanceId)
                .AsAsyncEnumerable()
                .Where(row => request.Accepts(Deserialize<JobExecutionTemplate>(row.TemplateJson)))
                .Take(limit).ToListAsync(token);

        var parameters = new List<object> { job.SchedulerScopeKey, job.OwnerKey, job.JobKey, now, limit };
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
        var sql = "SELECT * FROM " + TableSql<JobExecutionEntity>(context)
            + " WHERE \"SchedulerScopeKey\" = {0} AND \"OwnerKey\" = {1} AND \"JobKey\" = {2}"
            + " AND \"State\" = 'Queued' AND \"AvailableAtUtcTicks\" <= {3}" + filter
            + " ORDER BY \"AvailableAtUtcTicks\", \"CreatedAtUtcTicks\", \"InstanceId\" LIMIT {4} FOR UPDATE SKIP LOCKED";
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

    private static async Task<JobExecutionEntity?> LockExecutionAsync(
        JobSchedulerDbContext context, string scope, string instance, CancellationToken token, bool skipLocked = false)
    {
        if (!UsesNativeRowLocks(context))
        {
            return await context.Executions.SingleOrDefaultAsync(
                row => row.SchedulerScopeKey == scope && row.InstanceId == instance, token);
        }

        var sql = "SELECT * FROM " + TableSql<JobExecutionEntity>(context)
                  + " WHERE \"SchedulerScopeKey\" = {0} AND \"InstanceId\" = {1} FOR UPDATE" + (skipLocked ? " SKIP LOCKED" : "");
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
        [CallerMemberName] string operationName = "",
        CancellationToken requestDeadline = default, bool skipLocked = false) =>
        WriteAsync(async (context, token) =>
        {
            var execution = await LockExecutionAsync(context, scope, instance, token, skipLocked);
            return await operation(context, execution, token);
        }, cancellationToken, operationName, requestDeadline);
}
