using Microsoft.EntityFrameworkCore;
using Monica.JobScheduler.EfCore.Entities;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.EfCore;

/// <summary>
/// Implements the recurring-cursor half of the relational scheduler store.
/// </summary>
public sealed partial class EfCoreJobSchedulerStore
{
    /// <inheritdoc />
    public Task<JobScheduleWindow> GetScheduleWindowAsync(string schedulerScopeKey,
        IReadOnlyCollection<string> ownerKeys, int maxCount, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);
        var keys = ownerKeys.Distinct(StringComparer.Ordinal).ToArray();
        if (keys.Length == 0) return Task.FromResult(new JobScheduleWindow([], default, null));
        return ReadAsync(async (db, token) =>
        {
            List<ScheduleRow> rows;
            if (UsesNativeRowLocks(db))
            {
                // No policy or execution template crosses the wire on a poll, even for overdue jobs.
                var sql = $$"""
                    SELECT "OwnerKey", "JobKey", "NextOccurrenceUtcTicks" AS "Due", "CursorVersion",
                           {{DATABASE_STATEMENT_TICKS_SQL}} AS "Observed"
                    FROM {{TableSql<JobDefinitionEntity>(db)}}
                    WHERE "SchedulerScopeKey" = {0} AND "OwnerKey" = ANY ({2})
                        AND "IsPresent" AND "SuspensionReasons" = 0 AND "NextOccurrenceUtcTicks" IS NOT NULL
                    ORDER BY "NextOccurrenceUtcTicks", "OwnerKey", "JobKey" LIMIT {1}
                    """;
                rows = await db.Database.SqlQueryRaw<ScheduleRow>(sql, schedulerScopeKey, maxCount, keys).ToListAsync(token);
            }
            else
            {
                var ticks = ToTicks(UtcNow);
                rows = await db.Definitions.AsNoTracking()
                    .Where(job => job.SchedulerScopeKey == schedulerScopeKey && keys.Contains(job.OwnerKey)
                        && job.IsPresent && job.SuspensionReasons == JobRecurringScheduleSuspensionReason.None
                        && job.NextOccurrenceUtcTicks != null)
                    .OrderBy(job => job.NextOccurrenceUtcTicks).ThenBy(job => job.OwnerKey).ThenBy(job => job.JobKey)
                    .Take(maxCount).Select(job => new ScheduleRow
                    {
                        OwnerKey = job.OwnerKey, JobKey = job.JobKey, Due = job.NextOccurrenceUtcTicks!.Value,
                        CursorVersion = job.CursorVersion, Observed = ticks
                    }).ToListAsync(token);
            }

            if (rows.Count == 0) return new JobScheduleWindow([], default, null);
            var now = FromTicks(rows[0].Observed);
            var due = new List<RecurringOccurrenceMaterialization>();
            foreach (var row in rows)
            {
                if (row.Due > row.Observed) return new JobScheduleWindow(due, now, FromTicks(row.Due));
                var key = new RecurringScheduleCursorKey
                {
                    SchedulerScopeKey = schedulerScopeKey, OwnerKey = row.OwnerKey, JobKey = row.JobKey
                };
                due.Add(RecurringOccurrenceMaterialization.Create(key, row.CursorVersion, FromTicks(row.Due)));
            }
            return new JobScheduleWindow(due, now, due.Count == maxCount ? now : null);
        }, cancellationToken);
    }

    private sealed class ScheduleRow
    {
        public string OwnerKey { get; set; } = "";
        public string JobKey { get; set; } = "";
        public long Due { get; set; }
        public long CursorVersion { get; set; }
        public long Observed { get; set; }
    }

    /// <inheritdoc />
    public Task<RecurringMaterializationResult> TryMaterializeRecurringOccurrenceAsync(
        RecurringOccurrenceMaterialization materialization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(materialization);
        materialization.Validate();
        return WriteJobAsync(materialization.CursorKey.SchedulerScopeKey, materialization.CursorKey.OwnerKey,
            materialization.CursorKey.JobKey, async (dbContext, cursor, token) =>
        {
            if (cursor is null || cursor.ScheduleJson.Length == 0)
            {
                return new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.CursorNotFound
                };
            }

            var template = Deserialize<JobExecutionTemplate>(cursor.TemplateJson);
            var cursorSchedule = Deserialize<RecurringScheduleDefinition>(cursor.ScheduleJson);
            if (cursor.SuspensionReasons != JobRecurringScheduleSuspensionReason.None)
            {
                return new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.Suspended,
                    Cursor = ToCursor(cursor, template, cursorSchedule)
                };
            }
            var expectedOccurrenceTicks = ToTicks(materialization.ExpectedOccurrenceUtc);
            if (cursor.CursorVersion != materialization.ExpectedVersion
                || cursor.NextOccurrenceUtcTicks != expectedOccurrenceTicks)
            {
                return new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.StaleCursor,
                    Cursor = ToCursor(cursor, template, cursorSchedule)
                };
            }

            var admission = JobExecutionAdmission.Scheduled(materialization, template);
            var state = await ReadScheduleAdmissionAsync(dbContext, admission.Request, cursor.MaxConcurrency, token);
            var now = state.Now;
            if (expectedOccurrenceTicks > ToTicks(now))
            {
                return new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.NotDue,
                    Cursor = ToCursor(cursor, template, cursorSchedule)
                };
            }

            // Advance from the store clock to coalesce missed occurrences.
            var nextOccurrence = cursorSchedule.GetNextOccurrence(now);
            var execution = state.Outstanding < cursor.MaxConcurrency
                ? await EnqueueAsync(dbContext, admission, cursor, token, state)
                : null;
            if (execution is null)
            {
                cursor.SkippedCount++;
                cursor.LastSkippedAtUtcTicks = ToTicks(now);
            }
            cursor.NextOccurrenceUtcTicks = ToTicks(nextOccurrence);
            cursor.CursorVersion++;
            cursor.UpdatedAtUtcTicks = ToTicks(now);
            cursor.ConcurrencyToken = NewVersion();

            return new RecurringMaterializationResult
            {
                Status = execution is null ? RecurringMaterializationStatus.Skipped : RecurringMaterializationStatus.Materialized,
                Execution = execution,
                Cursor = ToCursor(cursor, template, cursorSchedule)
            };
        }, cancellationToken, skipLocked: true);
    }

    private readonly record struct ScheduleAdmission(DateTimeOffset Now, JobExecutionEntity? Existing, int Outstanding);

    private async Task<ScheduleAdmission> ReadScheduleAdmissionAsync(
        JobSchedulerDbContext db, JobEnqueueRequest request, int capacity, CancellationToken token)
    {
        var executions = db.Executions.AsNoTracking().Where(row => row.SchedulerScopeKey == request.SchedulerScopeKey);
        var active = executions.Where(row => row.OwnerKey == request.OwnerKey && row.JobKey == request.JobKey
                && (row.State == JobExecutionState.Queued || row.State == JobExecutionState.Running))
            .Select(row => row.InstanceId).Take(capacity);
        if (UsesNativeRowLocks(db))
        {
            // Use one fresh statement after locking the job. The clock supplies a row even for a new ID.
            return await DatabaseClockTicks(db)
                .LeftJoin(executions, _ => request.InstanceId, row => row.InstanceId,
                    (ticks, row) => new ScheduleAdmission(FromTicks(ticks), row, active.Count()))
                .SingleAsync(token);
        }

        return new ScheduleAdmission(await GetUtcNowAsync(db, token),
            await executions.SingleOrDefaultAsync(row => row.InstanceId == request.InstanceId, token),
            await active.CountAsync(token));
    }

    private static void ClearCursor(JobDefinitionEntity entity)
    {
        entity.TemplateJson = entity.ScheduleJson = string.Empty;
        entity.NextOccurrenceUtcTicks = null;
        entity.SuspensionReasons = JobRecurringScheduleSuspensionReason.None;
        entity.CursorVersion++;
        entity.ConcurrencyToken = NewVersion();
    }

    private static void ApplyCursor(JobDefinition definition, JobDefinitionEntity entity, DateTimeOffset now)
    {
        var current = entity.ScheduleJson.Length == 0 ? null : ToCursor(entity);
        var next = RecurringScheduleCursor.Reconcile(definition, current, now);
        if (ReferenceEquals(next, current)) return;
        if (next is null)
        {
            ClearCursor(entity);
            return;
        }
        entity.TemplateJson = Serialize(next.Template);
        entity.ScheduleJson = Serialize(next.Schedule);
        entity.NextOccurrenceUtcTicks = ToTicks(next.NextOccurrenceUtc);
        entity.SuspensionReasons = next.SuspensionReasons;
        entity.CursorVersion = Math.Max(entity.CursorVersion + 1, next.Version);
        entity.UpdatedAtUtcTicks = ToTicks(now);
        entity.ConcurrencyToken = NewVersion();
    }

    private static RecurringScheduleCursor ToCursor(JobDefinitionEntity entity) =>
        ToCursor(
            entity,
            Deserialize<JobExecutionTemplate>(entity.TemplateJson),
            Deserialize<RecurringScheduleDefinition>(entity.ScheduleJson));

    private static RecurringScheduleCursor ToCursor(
        JobDefinitionEntity entity,
        JobExecutionTemplate template,
        RecurringScheduleDefinition schedule) => new()
    {
        Key = new RecurringScheduleCursorKey
        {
            SchedulerScopeKey = entity.SchedulerScopeKey,
            OwnerKey = entity.OwnerKey,
            JobKey = entity.JobKey
        },
        Template = template,
        Schedule = schedule,
        NextOccurrenceUtc = FromTicks(entity.NextOccurrenceUtcTicks),
        SuspensionReasons = entity.SuspensionReasons,
        Version = entity.CursorVersion,
        UpdatedAtUtc = FromTicks(entity.UpdatedAtUtcTicks)
    };
}
