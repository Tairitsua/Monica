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
    public async Task<IReadOnlyList<RecurringScheduleCursor>> GetDueRecurringSchedulesAsync(
        string schedulerScopeKey, string ownerKey, int maxCount, CancellationToken cancellationToken = default) =>
        (await GetScheduleWindowAsync(schedulerScopeKey, [ownerKey], maxCount, cancellationToken)).Due;

    /// <inheritdoc />
    public Task<JobScheduleWindow> GetScheduleWindowAsync(string schedulerScopeKey,
        IReadOnlyCollection<string> ownerKeys, int maxCount, CancellationToken cancellationToken = default)
    {
        JobSchedulerIdentity.ValidateStandard(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = UtcNow;
            var rows = _recurringCursors.Values.Where(cursor => cursor.Key.SchedulerScopeKey == schedulerScopeKey
                    && ownerKeys.Contains(cursor.Key.OwnerKey) && !cursor.IsSuspended && cursor.NextOccurrenceUtc.HasValue)
                .OrderBy(cursor => cursor.NextOccurrenceUtc).ThenBy(cursor => cursor.Key.OwnerKey, StringComparer.Ordinal)
                .ThenBy(cursor => cursor.Key.JobKey, StringComparer.Ordinal).Take(maxCount).ToArray();
            var due = rows.TakeWhile(cursor => cursor.NextOccurrenceUtc <= now).ToArray();
            var delay = rows.Length == due.Length ? (rows.Length == maxCount ? TimeSpan.Zero : (TimeSpan?)null)
                : rows[due.Length].NextOccurrenceUtc - now;
            return Task.FromResult(new JobScheduleWindow(due, delay));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetClaimableOwnersAsync(string schedulerScopeKey,
        IReadOnlyCollection<string> ownerKeys, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = UtcNow;
            return Task.FromResult<IReadOnlyList<string>>(_executionInstances.Values
                .Where(row => row.Template.SchedulerScopeKey == schedulerScopeKey && ownerKeys.Contains(row.Template.OwnerKey)
                    && row.State == JobExecutionState.Queued && row.AvailableAtUtc <= now && HasCapacity(row.Template))
                .Select(row => row.Template.OwnerKey).Distinct().ToArray());
        }
    }

    /// <inheritdoc />
    public Task<RecurringMaterializationResult> TryMaterializeRecurringOccurrenceAsync(
        RecurringOccurrenceMaterialization materialization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(materialization);
        materialization.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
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
            var definition = _definitions[key];
            var capacity = definition.EffectiveConfiguration.MaxConcurrency;
            var execution = CountOutstandingExecutionsUnsafe(template, capacity) < capacity
                ? EnqueueUnsafe(JobExecutionAdmission.Scheduled(materialization, template), now)
                : null;
            if (execution is null)
                _definitions[key] = definition with { SkippedCount = definition.SkippedCount + 1, LastSkippedAtUtc = now };
            _recurringCursors[key] = cursor = cursor with
            {
                NextOccurrenceUtc = nextOccurrence, Version = cursor.Version + 1, UpdatedAtUtc = now
            };

            return Task.FromResult(new RecurringMaterializationResult
            {
                Status = execution is null ? RecurringMaterializationStatus.Skipped : RecurringMaterializationStatus.Materialized,
                Execution = execution,
                Cursor = cursor
            });
        }
    }
}
