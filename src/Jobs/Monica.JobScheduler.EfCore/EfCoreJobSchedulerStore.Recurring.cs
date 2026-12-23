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
    public async Task<IReadOnlyList<RecurringScheduleCursor>> GetDueRecurringSchedulesAsync(
        string schedulerScopeKey, string ownerKey, int maxCount, CancellationToken cancellationToken = default) =>
        (await GetScheduleWindowAsync(schedulerScopeKey, [ownerKey], maxCount, cancellationToken)).Due;

    /// <inheritdoc />
    public Task<JobScheduleWindow> GetScheduleWindowAsync(string schedulerScopeKey,
        IReadOnlyCollection<string> ownerKeys, int maxCount, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);
        var keys = ownerKeys.Distinct(StringComparer.Ordinal).ToArray();
        if (keys.Length == 0) return Task.FromResult(new JobScheduleWindow([], null));
        return ReadAsync(async (db, token) =>
        {
            if (UsesNativeRowLocks(db))
            {
                // One clock sample and one round trip across all owners. Future jobs only contribute their
                // earliest timestamp; never transfer a dormant catalog's serialized templates on each poll.
                var args = new List<object> { schedulerScopeKey, maxCount };
                args.AddRange(keys);
                var list = string.Join(",", Enumerable.Range(2, keys.Length).Select(Placeholder));
                var sql = $"""
                    WITH plans AS (
                        SELECT "OwnerKey", "JobKey", "NextOccurrenceUtcTicks" AS "Due", "CursorVersion",
                               "UpdatedAtUtcTicks", "TemplateJson", "ScheduleJson", {DATABASE_STATEMENT_TICKS_SQL} AS "Observed"
                        FROM {TableSql<JobDefinitionEntity>(db)}
                        WHERE "SchedulerScopeKey" = {Placeholder(0)} AND "OwnerKey" IN ({list})
                          AND "IsPresent" AND "SuspensionReasons" = 0 AND "NextOccurrenceUtcTicks" IS NOT NULL
                    )
                    SELECT "OwnerKey", "JobKey", "Due", "CursorVersion", "UpdatedAtUtcTicks", "Observed",
                           CASE WHEN "Due" <= "Observed" THEN "TemplateJson" ELSE '' END AS "TemplateJson",
                           CASE WHEN "Due" <= "Observed" THEN "ScheduleJson" ELSE '' END AS "ScheduleJson"
                    FROM plans
                    ORDER BY "Due", "OwnerKey", "JobKey" LIMIT {Placeholder(1)}
                    """;
                var rows = await db.Database.SqlQueryRaw<ScheduleRow>(sql, args.ToArray()).ToListAsync(token);
                var due = new List<RecurringScheduleCursor>();
                foreach (var row in rows)
                {
                    if (row.Due > row.Observed)
                        return new JobScheduleWindow(due, TimeSpan.FromTicks(row.Due - row.Observed));
                    due.Add(new RecurringScheduleCursor
                    {
                        Key = new() { SchedulerScopeKey = schedulerScopeKey, OwnerKey = row.OwnerKey, JobKey = row.JobKey },
                        Version = row.CursorVersion, NextOccurrenceUtc = FromTicks(row.Due),
                        UpdatedAtUtc = FromTicks(row.UpdatedAtUtcTicks),
                        Template = Deserialize<JobExecutionTemplate>(row.TemplateJson),
                        Schedule = Deserialize<RecurringScheduleDefinition>(row.ScheduleJson)
                    });
                }
                return new JobScheduleWindow(due, due.Count == maxCount ? TimeSpan.Zero : null);
            }

            var now = UtcNow;
            var jobs = await db.Definitions.AsNoTracking()
                .Where(job => job.SchedulerScopeKey == schedulerScopeKey && keys.Contains(job.OwnerKey)
                    && job.IsPresent && job.SuspensionReasons == JobRecurringScheduleSuspensionReason.None
                    && job.NextOccurrenceUtcTicks != null)
                .OrderBy(job => job.NextOccurrenceUtcTicks).ThenBy(job => job.OwnerKey).ThenBy(job => job.JobKey)
                .Take(maxCount).ToListAsync(token);
            var cursors = jobs.TakeWhile(job => job.NextOccurrenceUtcTicks <= ToTicks(now)).Select(ToCursor).ToList();
            var delay = cursors.Count == jobs.Count
                ? (jobs.Count == maxCount ? TimeSpan.Zero : (TimeSpan?)null)
                : FromTicks(jobs[cursors.Count].NextOccurrenceUtcTicks) - now;
            return new JobScheduleWindow(cursors, delay);
        }, cancellationToken);
    }

    private static string Placeholder(int position) => "{" + position + "}";

    private sealed class ScheduleRow
    {
        public string OwnerKey { get; set; } = "";
        public string JobKey { get; set; } = "";
        public long Due { get; set; }
        public long CursorVersion { get; set; }
        public long UpdatedAtUtcTicks { get; set; }
        public long Observed { get; set; }
        public string TemplateJson { get; set; } = "";
        public string ScheduleJson { get; set; } = "";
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
            var now = await GetUtcNowAsync(dbContext, token);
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

            if (expectedOccurrenceTicks > ToTicks(now))
            {
                return new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.NotDue,
                    Cursor = ToCursor(cursor, template, cursorSchedule)
                };
            }

            // Advance from the store clock so a delayed coordinator coalesces missed occurrences.
            var nextOccurrence = cursorSchedule.GetNextOccurrence(now);
            var capacity = cursor.MaxConcurrency;
            var outstandingCount = await CountOutstandingExecutionsAsync(dbContext, template, capacity, token);
            var execution = outstandingCount < capacity
                ? await EnqueueAsync(dbContext, JobExecutionAdmission.Scheduled(materialization, template), cursor, token, now)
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
