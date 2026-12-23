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
    public Task<IReadOnlyList<RecurringScheduleCursor>> GetDueRecurringSchedulesAsync(
        string schedulerScopeKey,
        string ownerKey,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ValidateIdentity(ownerKey, nameof(ownerKey));
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), maxCount, "Result count must be greater than zero.");
        }
        return ReadAsync(async (dbContext, token) =>
        {
            var nowTicks = ToTicks(await GetUtcNowAsync(dbContext, token));
            var entities = await dbContext.RecurringCursors.AsNoTracking()
                .Where(item => item.SchedulerScopeKey == schedulerScopeKey
                               && item.OwnerKey == ownerKey
                               && item.SuspensionReasons == JobRecurringScheduleSuspensionReason.None
                               && item.NextOccurrenceUtcTicks != null
                               && item.NextOccurrenceUtcTicks <= nowTicks)
                .OrderBy(item => item.NextOccurrenceUtcTicks)
                .ThenBy(item => item.JobKey)
                .Take(maxCount)
                .ToListAsync(token);
            return (IReadOnlyList<RecurringScheduleCursor>)entities.Select(ToCursor).ToList();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<RecurringMaterializationResult> TryMaterializeRecurringOccurrenceAsync(
        RecurringOccurrenceMaterialization materialization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(materialization);
        materialization.Validate();
        materialization.CoordinatorLease?.ValidatePartition(materialization.CursorKey.SchedulerScopeKey, "owner:" + materialization.CursorKey.OwnerKey);
        return WriteJobAsync(materialization.CursorKey.SchedulerScopeKey, materialization.CursorKey.OwnerKey,
            materialization.CursorKey.JobKey, async (dbContext, gate, token) =>
        {
            var now = await GetUtcNowAsync(dbContext, token);
            var cursor = await LoadCursorAsync(dbContext, materialization.CursorKey, token);
            if (cursor is null)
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
            var capacity = gate!.MaxConcurrency;
            var outstandingCount = await CountOutstandingExecutionsAsync(dbContext, template, capacity, token);
            var admission = JobExecutionAdmission.Scheduled(materialization, template, outstandingCount, capacity);
            var execution = await EnqueueAsync(dbContext, admission, token, now);
            cursor.NextOccurrenceUtcTicks = ToTicks(nextOccurrence);
            cursor.CursorVersion++;
            cursor.UpdatedAtUtcTicks = ToTicks(now);
            cursor.ConcurrencyToken = NewVersion();

            return new RecurringMaterializationResult
            {
                Status = RecurringMaterializationStatus.Materialized,
                Execution = execution,
                Cursor = ToCursor(cursor, template, cursorSchedule)
            };
        }, cancellationToken, materialization.CoordinatorLease);
    }

    private static Task<JobRecurringCursorEntity?> LoadCursorAsync(
        JobSchedulerDbContext dbContext,
        RecurringScheduleCursorKey key,
        CancellationToken cancellationToken) =>
        dbContext.RecurringCursors.SingleOrDefaultAsync(item =>
            item.SchedulerScopeKey == key.SchedulerScopeKey
            && item.OwnerKey == key.OwnerKey
            && item.JobKey == key.JobKey, cancellationToken);

    private static void ApplyCursor(JobSchedulerDbContext db, JobDefinition definition,
        JobRecurringCursorEntity? entity, DateTimeOffset now)
    {
        var current = entity is null ? null : ToCursor(entity);
        var next = RecurringScheduleCursor.Reconcile(definition, current, now);
        if (ReferenceEquals(next, current)) return;
        if (next is null)
        {
            db.RecurringCursors.Remove(entity!);
            return;
        }
        if (entity is null)
        {
            entity = new JobRecurringCursorEntity
            {
                SchedulerScopeKey = next.Key.SchedulerScopeKey, OwnerKey = next.Key.OwnerKey, JobKey = next.Key.JobKey
            };
            db.RecurringCursors.Add(entity);
        }

        entity.TemplateJson = Serialize(next.Template);
        entity.ScheduleJson = Serialize(next.Schedule);
        entity.NextOccurrenceUtcTicks = ToTicks(next.NextOccurrenceUtc);
        entity.SuspensionReasons = next.SuspensionReasons;
        entity.CursorVersion = next.Version;
        entity.UpdatedAtUtcTicks = ToTicks(now);
        entity.ConcurrencyToken = NewVersion();
    }

    private static RecurringScheduleCursor ToCursor(JobRecurringCursorEntity entity) =>
        ToCursor(
            entity,
            Deserialize<JobExecutionTemplate>(entity.TemplateJson),
            Deserialize<RecurringScheduleDefinition>(entity.ScheduleJson));

    private static RecurringScheduleCursor ToCursor(
        JobRecurringCursorEntity entity,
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
