using Microsoft.Extensions.Logging;

namespace Monica.JobScheduler.Models.Execution;

/// <summary>Describes a retained event without its free-form log, exception or cancellation message.</summary>
public sealed record JobExecutionHistoryMetadata(
    DateTimeOffset TimestampUtc,
    JobExecutionHistoryKind Kind,
    JobExecutionState? PreviousState,
    JobExecutionState? NewState,
    LogLevel LogLevel,
    string? WorkerInstanceId);

/// <summary>Exposes execution identity, state and timings without arguments or raw diagnostic text.</summary>
public sealed record JobExecutionSummary
{
    /// <summary>
    /// Gets the unique caller- or scheduler-assigned execution identifier.
    /// </summary>
    public required string InstanceId { get; init; }

    /// <summary>
    /// Gets the immutable declaration snapshot captured when the execution or skipped occurrence was recorded.
    /// </summary>
    public required JobExecutionTemplate Template { get; init; }

    /// <summary>
    /// Gets how this execution entered the durable ledger.
    /// </summary>
    public JobExecutionOrigin Origin { get; init; }

    /// <summary>
    /// Gets the scheduled recurring occurrence represented by this execution, when it originated from the schedule.
    /// Operator run-now executions do not have a scheduled occurrence.
    /// </summary>
    public DateTimeOffset? RecurringOccurrenceUtc { get; init; }

    /// <summary>
    /// Gets why this execution was skipped before entering the queue, or <see langword="null"/> otherwise.
    /// </summary>
    public JobExecutionSkipReason? SkipReason { get; init; }

    /// <summary>
    /// Gets the earliest UTC time at which a worker may claim a queued execution. For a skipped schedule occurrence,
    /// this retains the occurrence time even though the entry is never claimable.
    /// </summary>
    public DateTimeOffset AvailableAtUtc { get; init; }

    /// <summary>
    /// Gets the current durable state.
    /// </summary>
    public JobExecutionState State { get; init; }

    /// <summary>
    /// Gets when the execution or skipped occurrence was durably recorded in UTC.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Gets when the most recent execution attempt began in UTC.
    /// </summary>
    public DateTimeOffset? StartedAtUtc { get; init; }

    /// <summary>
    /// Gets when the execution reached a terminal state in UTC.
    /// </summary>
    public DateTimeOffset? CompletedAtUtc { get; init; }

    /// <summary>
    /// Gets the number of times a worker has successfully claimed this execution.
    /// </summary>
    public int ExecutionAttempt { get; init; }

    /// <summary>
    /// Gets the number of failed attempts that have consumed retry policy.
    /// </summary>
    public int RetryAttempt { get; init; }

    /// <summary>
    /// Gets the number of expired worker leases recovered by the store.
    /// </summary>
    public int LeaseLossCount { get; init; }

    /// <summary>
    /// Gets the current worker instance while the execution is running.
    /// </summary>
    public string? RunningWorkerInstanceId { get; init; }

    /// <summary>
    /// Gets when the current execution lease expires in UTC.
    /// </summary>
    public DateTimeOffset? LeaseExpiresAtUtc { get; init; }

    /// <summary>
    /// Gets when cancellation was requested, if the request is still relevant to this execution.
    /// </summary>
    public DateTimeOffset? CancellationRequestedAtUtc { get; init; }

    /// <summary>
    /// Gets message-free history metadata for a detail read;
    /// queue pages and mutation results return an empty collection to keep operational paths bounded.
    /// </summary>
    public IReadOnlyList<JobExecutionHistoryMetadata> History { get; init; } = [];

    /// <summary>
    /// Gets whether this execution has reached a terminal state.
    /// </summary>
    public bool IsTerminal => State is JobExecutionState.Succeeded
        or JobExecutionState.Failed
        or JobExecutionState.Cancelled
        or JobExecutionState.Skipped;

    internal static JobExecutionSummary From(JobExecutionInstance source, bool includeHistory = false) => new()
    {
        InstanceId = source.InstanceId,
        Template = source.Template,
        Origin = source.Origin,
        RecurringOccurrenceUtc = source.RecurringOccurrenceUtc,
        SkipReason = source.SkipReason,
        AvailableAtUtc = source.AvailableAtUtc,
        State = source.State,
        CreatedAtUtc = source.CreatedAtUtc,
        StartedAtUtc = source.StartedAtUtc,
        CompletedAtUtc = source.CompletedAtUtc,
        ExecutionAttempt = source.ExecutionAttempt,
        RetryAttempt = source.RetryAttempt,
        LeaseLossCount = source.LeaseLossCount,
        RunningWorkerInstanceId = source.RunningWorkerInstanceId,
        LeaseExpiresAtUtc = source.LeaseExpiresAtUtc,
        CancellationRequestedAtUtc = source.CancellationRequestedAtUtc,
        History = includeHistory
            ? source.History.Select(entry => new JobExecutionHistoryMetadata(entry.TimestampUtc, entry.Kind,
                entry.PreviousState, entry.NewState, entry.LogLevel, entry.WorkerInstanceId)).ToArray()
            : []
    };
}

/// <summary>Arguments and raw retained messages available only through the sensitive execution read.</summary>
public sealed record JobExecutionSensitiveDetail(string InstanceId, string? JobArgs, IReadOnlyList<JobExecutionHistoryEntry> History);

/// <summary>Reports the cancellation outcome without returning a store snapshot.</summary>
public sealed record JobCancellationSummary(JobCancellationStatus Status, JobExecutionSummary? Execution);
