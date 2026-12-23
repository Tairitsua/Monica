using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Utils;

namespace Monica.JobScheduler.Models.Execution;

/// <summary>
/// Identifies the independent reasons that currently prevent automatic recurring occurrence materialization.
/// </summary>
[Flags]
public enum JobRecurringScheduleSuspensionReason
{
    /// <summary>
    /// Automatic recurring occurrence materialization is allowed.
    /// </summary>
    None = 0,

    /// <summary>
    /// The definition's effective policy, including its declaration default and operator override, prevents
    /// automatic materialization.
    /// </summary>
    OperatorPolicy = 1 << 0,

    /// <summary>
    /// The scheduler host is running in Manual mode, where occurrences are admitted only explicitly.
    /// </summary>
    Manual = 1 << 1
}

/// <summary>
/// Captures the effective recurring schedule needed to calculate occurrences after a scheduler restart.
/// </summary>
/// <remarks>
/// Cron evaluation uses the persisted timezone identifier. The optional boundaries are absolute UTC instants, so a
/// different host replica evaluates the same immutable schedule deterministically.
/// </remarks>
public sealed record RecurringScheduleDefinition
{
    /// <summary>
    /// Gets the effective code-declared or operator-overridden Cron expression.
    /// </summary>
    public required string CronExpression { get; init; }

    /// <summary>
    /// Gets the immutable system time-zone identifier used to evaluate the cron expression.
    /// </summary>
    public required string TimeZoneId { get; init; }

    /// <summary>
    /// Gets the optional inclusive UTC start boundary.
    /// </summary>
    public DateTimeOffset? StartTimeUtc { get; init; }

    /// <summary>
    /// Gets the optional inclusive UTC end boundary.
    /// </summary>
    public DateTimeOffset? EndTimeUtc { get; init; }

    /// <summary>
    /// Calculates the first occurrence strictly after the supplied UTC instant while honoring the schedule's
    /// inclusive start and end boundaries.
    /// </summary>
    /// <param name="afterUtc">The exclusive instant after which to search. Non-UTC offsets are normalized to UTC.</param>
    /// <returns>The next occurrence in UTC, or <see langword="null"/> when the schedule is exhausted.</returns>
    internal DateTimeOffset? GetNextOccurrence(DateTimeOffset afterUtc)
    {
        var normalizedAfterUtc = afterUtc.ToUniversalTime();
        var searchFrom = StartTimeUtc is { } start && normalizedAfterUtc < start
            ? start.AddTicks(-1)
            : normalizedAfterUtc;
        var timezone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        var occurrence = CronHelper.Parse(CronExpression).GetNextOccurrence(searchFrom, timezone);
        if (occurrence is null)
        {
            return null;
        }

        var result = occurrence.Value.ToUniversalTime();
        return EndTimeUtc is { } end && result > end ? null : result;
    }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(CronExpression);
        ArgumentException.ThrowIfNullOrWhiteSpace(TimeZoneId);
        try
        {
            _ = CronHelper.Parse(CronExpression);
        }
        catch (Exception exception)
        {
            throw new ArgumentException(
                $"Recurring schedule Cron expression '{CronExpression}' is invalid.",
                nameof(CronExpression),
                exception);
        }
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new ArgumentException(
                $"Recurring schedule timezone '{TimeZoneId}' is not available.",
                nameof(TimeZoneId),
                exception);
        }

        if (StartTimeUtc is { } startBoundary && startBoundary.Offset != TimeSpan.Zero
            || EndTimeUtc is { } endBoundary && endBoundary.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Recurring schedule boundaries must use the UTC offset.");
        }

        if (StartTimeUtc is { } start && EndTimeUtc is { } end && end < start)
        {
            throw new ArgumentException("Recurring schedule end time cannot precede its start time.");
        }
    }
}

/// <summary>
/// Identifies one durable recurring schedule cursor for an owner-scoped job.
/// </summary>
public sealed record RecurringScheduleCursorKey
{
    /// <summary>
    /// Gets the scheduler scope containing the cursor.
    /// </summary>
    public required string SchedulerScopeKey { get; init; }

    /// <summary>
    /// Gets the owner of the recurring job.
    /// </summary>
    public required string OwnerKey { get; init; }

    /// <summary>
    /// Gets the owner-scoped logical job key represented by the cursor.
    /// </summary>
    public required string JobKey { get; init; }

    internal void Validate()
    {
        JobSchedulerIdentity.ValidateStandard(SchedulerScopeKey, nameof(SchedulerScopeKey));
        JobSchedulerIdentity.ValidateStandard(OwnerKey, nameof(OwnerKey));
        JobSchedulerIdentity.ValidateJobKey(JobKey, nameof(JobKey));
    }
}

/// <summary>
/// Provides an immutable snapshot of a persistent recurring schedule cursor.
/// </summary>
public sealed record RecurringScheduleCursor
{
    /// <summary>
    /// Gets the cursor identity.
    /// </summary>
    public required RecurringScheduleCursorKey Key { get; init; }

    /// <summary>
    /// Gets the effective execution template used for future materialized occurrences. Policy updates replace this
    /// snapshot without mutating executions already queued or running.
    /// </summary>
    public required JobExecutionTemplate Template { get; init; }

    /// <summary>
    /// Gets the effective schedule used to calculate the next occurrence.
    /// </summary>
    public required RecurringScheduleDefinition Schedule { get; init; }

    /// <summary>
    /// Gets the next occurrence in UTC, or <see langword="null"/> when no future occurrence exists.
    /// </summary>
    public DateTimeOffset? NextOccurrenceUtc { get; init; }

    /// <summary>
    /// Gets the independent reasons that prevent automatic recurring occurrence materialization.
    /// </summary>
    public JobRecurringScheduleSuspensionReason SuspensionReasons { get; init; }

    /// <summary>
    /// Gets whether any reason currently prevents automatic recurring occurrence materialization.
    /// </summary>
    public bool IsSuspended => SuspensionReasons != JobRecurringScheduleSuspensionReason.None;

    /// <summary>
    /// Gets the compare-and-swap version used to fence stale scheduling replicas.
    /// </summary>
    public long Version { get; init; }

    /// <summary>
    /// Gets when the cursor was last changed in UTC.
    /// </summary>
    public DateTimeOffset UpdatedAtUtc { get; init; }

    // Both declaration publication and operator edits derive the cursor from the same effective policy.
    internal static RecurringScheduleCursor? Reconcile(JobDefinition definition, RecurringScheduleCursor? current,
        DateTimeOffset now, bool manual = false)
    {
        if (!definition.IsPresent || definition.Declaration.JobType != JobType.Recurring) return null;
        var effective = definition.EffectiveConfiguration;
        var template = definition.CreateExecutionTemplate(effective);
        var schedule = effective.Schedule!;
        var reasons = manual ? JobRecurringScheduleSuspensionReason.Manual : JobRecurringScheduleSuspensionReason.None;
        if (effective.IsDisabled) reasons |= JobRecurringScheduleSuspensionReason.OperatorPolicy;
        if (current is not null && current.Schedule == schedule && current.Template == template
            && current.SuspensionReasons == reasons) return current;

        // A retained override can conflict with a newly published declaration's other time boundary.
        if (schedule.EndTimeUtc < schedule.StartTimeUtc)
            throw new ArgumentException($"The effective schedule for '{template.JobKey}' ends before it starts.");

        return new RecurringScheduleCursor
        {
            Key = current?.Key ?? new RecurringScheduleCursorKey
            {
                SchedulerScopeKey = definition.SchedulerScopeKey, OwnerKey = definition.OwnerKey, JobKey = template.JobKey
            },
            Template = template,
            Schedule = schedule,
            SuspensionReasons = reasons,
            // Preserve overdue work on unrelated edits. Only a new schedule or resume starts prospectively.
            NextOccurrenceUtc = reasons != JobRecurringScheduleSuspensionReason.None ? null
                : current is null || current.IsSuspended || current.Schedule != schedule
                    ? schedule.GetNextOccurrence(now) : current.NextOccurrenceUtc,
            Version = (current?.Version ?? 0) + 1,
            UpdatedAtUtc = now
        };
    }
}

/// <summary>
/// Requests atomic materialization and cursor advancement for one due recurring occurrence.
/// </summary>
public sealed record RecurringOccurrenceMaterialization
{
    /// <summary>
    /// Gets the cursor being advanced.
    /// </summary>
    public required RecurringScheduleCursorKey CursorKey { get; init; }

    /// <summary>
    /// Gets the expected cursor version observed by a scheduling replica.
    /// </summary>
    public long ExpectedVersion { get; init; }

    /// <summary>
    /// Gets the exact occurrence expected at the cursor.
    /// </summary>
    public DateTimeOffset ExpectedOccurrenceUtc { get; init; }

    /// <summary>
    /// Gets the deterministic execution identifier assigned to this occurrence.
    /// </summary>
    public required string InstanceId { get; init; }

    /// <summary>
    /// Builds the same occurrence identity on every replica. The cursor version fences stale writes, but
    /// republishing a declaration does not change the identity of an occurrence at the same instant.
    /// </summary>
    public static RecurringOccurrenceMaterialization Create(
        RecurringScheduleCursorKey key, long version, DateTimeOffset occurrence)
    {
        var payload = string.Create(CultureInfo.InvariantCulture,
            $"{key.SchedulerScopeKey.Length}:{key.SchedulerScopeKey}{key.OwnerKey.Length}:{key.OwnerKey}{key.JobKey.Length}:{key.JobKey}|{occurrence.UtcTicks}");
        return new RecurringOccurrenceMaterialization
        {
            CursorKey = key, ExpectedVersion = version, ExpectedOccurrenceUtc = occurrence,
            InstanceId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))
        };
    }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(CursorKey);
        CursorKey.Validate();
        JobSchedulerIdentity.ValidateStandard(InstanceId, nameof(InstanceId));

        if (ExpectedVersion < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedVersion),
                ExpectedVersion,
                "A cursor version must be greater than zero.");
        }

        if (ExpectedOccurrenceUtc == default)
        {
            throw new ArgumentException("The expected occurrence is required.", nameof(ExpectedOccurrenceUtc));
        }

    }
}

/// <summary>
/// Describes the result of recurring occurrence materialization.
/// </summary>
public enum RecurringMaterializationStatus
{
    /// <summary>
    /// The occurrence was inserted and the cursor advanced atomically.
    /// </summary>
    Materialized,

    /// <summary>At capacity. The cursor advanced and the job's skip counter increased without creating an execution.</summary>
    Skipped,

    /// <summary>
    /// The cursor version or expected occurrence no longer matched.
    /// </summary>
    StaleCursor,

    /// <summary>
    /// The cursor does not exist.
    /// </summary>
    CursorNotFound,

    /// <summary>
    /// The expected occurrence has not become due yet.
    /// </summary>
    NotDue,

    /// <summary>
    /// The cursor is suspended or the current effective policy disabled the job during materialization.
    /// </summary>
    Suspended
}

/// <summary>
/// Reports the durable outcome of recurring occurrence materialization.
/// </summary>
public sealed record RecurringMaterializationResult
{
    /// <summary>
    /// Gets the materialization status.
    /// </summary>
    public RecurringMaterializationStatus Status { get; init; }

    /// <summary>
    /// Gets the materialized execution when one exists.
    /// </summary>
    public JobExecutionInstance? Execution { get; init; }

    /// <summary>
    /// Gets the resulting cursor when the cursor exists.
    /// </summary>
    public RecurringScheduleCursor? Cursor { get; init; }
}
