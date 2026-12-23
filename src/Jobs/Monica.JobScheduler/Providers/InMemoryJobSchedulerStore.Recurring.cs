using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.Providers;

/// <summary>
/// Implements the recurring-cursor half of the volatile scheduler store.
/// </summary>
public sealed partial class InMemoryJobSchedulerStore
{
    private readonly Dictionary<DefinitionKey, RecurringScheduleCursor> _recurringCursors = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<RecurringScheduleCursor>> GetDueRecurringSchedulesAsync(
        string schedulerScopeKey,
        string ownerKey,
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        JobSchedulerIdentity.ValidateStandard(schedulerScopeKey, nameof(schedulerScopeKey));
        JobSchedulerIdentity.ValidateStandard(ownerKey, nameof(ownerKey));
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), maxCount, "Result count must be greater than zero.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = UtcNow;
            IReadOnlyList<RecurringScheduleCursor> result = _recurringCursors
                .Where(pair => string.Equals(pair.Key.SchedulerScopeKey, schedulerScopeKey, StringComparison.Ordinal)
                               && string.Equals(pair.Key.OwnerKey, ownerKey, StringComparison.Ordinal))
                .Where(pair => !pair.Value.IsSuspended && pair.Value.NextOccurrenceUtc <= now)
                .OrderBy(pair => pair.Value.NextOccurrenceUtc)
                .ThenBy(pair => pair.Key.JobKey, StringComparer.Ordinal)
                .Take(maxCount)
                .Select(static pair => pair.Value)
                .ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<RecurringMaterializationResult> TryMaterializeRecurringOccurrenceAsync(
        RecurringOccurrenceMaterialization materialization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(materialization);
        materialization.Validate();
        materialization.CoordinatorLease?.ValidatePartition(materialization.CursorKey.SchedulerScopeKey, "owner:" + materialization.CursorKey.OwnerKey);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            ValidateCoordinatorLeaseUnsafe(materialization.CoordinatorLease);
            var expectedOccurrence = NormalizeUtc(materialization.ExpectedOccurrenceUtc);
            var key = new DefinitionKey(
                materialization.CursorKey.SchedulerScopeKey,
                materialization.CursorKey.OwnerKey,
                materialization.CursorKey.JobKey);
            if (!_recurringCursors.TryGetValue(key, out var cursor))
            {
                return Task.FromResult(new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.CursorNotFound
                });
            }

            var template = cursor.Template;
            if (cursor.IsSuspended)
            {
                return Task.FromResult(new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.Suspended,
                    Cursor = cursor
                });
            }

            if (cursor.Version != materialization.ExpectedVersion
                || cursor.NextOccurrenceUtc != expectedOccurrence)
            {
                return Task.FromResult(new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.StaleCursor,
                    Cursor = cursor
                });
            }

            var now = UtcNow;
            if (expectedOccurrence > now)
            {
                return Task.FromResult(new RecurringMaterializationResult
                {
                    Status = RecurringMaterializationStatus.NotDue,
                    Cursor = cursor
                });
            }

            // Advance from the store clock so a delayed coordinator coalesces missed occurrences.
            var nextOccurrence = cursor.Schedule.GetNextOccurrence(now);
            var capacity = ResolveCurrentMaxConcurrencyUnsafe(template);
            var admission = JobExecutionAdmission.Scheduled(
                materialization, template, CountOutstandingExecutionsUnsafe(template, capacity), capacity);
            var execution = EnqueueUnsafe(admission, now);
            _recurringCursors[key] = cursor = cursor with
            {
                NextOccurrenceUtc = nextOccurrence, Version = cursor.Version + 1, UpdatedAtUtc = now
            };

            return Task.FromResult(new RecurringMaterializationResult
            {
                Status = RecurringMaterializationStatus.Materialized,
                Execution = execution,
                Cursor = cursor
            });
        }
    }
}
