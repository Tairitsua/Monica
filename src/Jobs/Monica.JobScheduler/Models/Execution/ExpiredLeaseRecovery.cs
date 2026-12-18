namespace Monica.JobScheduler.Models.Execution;

/// <summary>
/// Defines one bounded expired-lease recovery pass and owns the policy that resolves each recovered
/// execution's durable outcome.
/// </summary>
public sealed record ExpiredLeaseRecoveryRequest
{
    /// <summary>Gets the automatic scope maintenance grant, when invoked by a hosted coordinator.</summary>
    public JobCoordinatorLeaseKey? CoordinatorLease { get; init; }

    /// <summary>
    /// Gets the scheduler scope to repair.
    /// </summary>
    public required string SchedulerScopeKey { get; init; }

    /// <summary>
    /// Gets the maximum number of expired leases repaired in one operation.
    /// </summary>
    public int MaxCount { get; init; } = 100;

    /// <summary>
    /// Gets the delay applied before a recovery-caused failed attempt becomes retryable.
    /// </summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets the maximum number of expired-lease recoveries one execution may accumulate before the recovery
    /// records a failed attempt instead of requeueing the execution again.
    /// </summary>
    public int MaxLeaseLossesBeforeFailure { get; init; } = 5;

    internal void Validate()
    {
        JobSchedulerIdentity.ValidateStandard(SchedulerScopeKey, nameof(SchedulerScopeKey));
        if (MaxCount < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxCount),
                MaxCount,
                "Recovery count must be greater than zero.");
        }

        if (RetryDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RetryDelay), RetryDelay, "Retry delay cannot be negative.");
        }

        if (MaxLeaseLossesBeforeFailure < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxLeaseLossesBeforeFailure),
                MaxLeaseLossesBeforeFailure,
                "The lease-loss budget must be greater than zero.");
        }
    }

    internal JobExecutionTransition ResolveOutcome(
        DateTimeOffset now,
        DateTimeOffset? attemptStartedAtUtc,
        JobExecutionTemplate template,
        int leaseLossCount,
        int retryAttempt,
        bool cancellationRequested)
    {
        if (cancellationRequested)
        {
            return new(JobExecutionState.Cancelled, "Expired lease recovered after cancellation was requested");
        }

        var losses = leaseLossCount + 1;
        var exceededTimeout = attemptStartedAtUtc is { } startedAt && now - startedAt > template.MaxExecutionTimeout;
        if (!exceededTimeout && losses < MaxLeaseLossesBeforeFailure)
        {
            return new(JobExecutionState.Queued, "Expired execution lease recovered", AvailableAtUtc: now,
                CountsLeaseLoss: true);
        }

        var reason = exceededTimeout
            ? "Expired lease recovered after the attempt exceeded MaxExecutionTimeout"
            : $"Expired lease recovered after {losses} lost leases";
        return JobExecutionTransition.Failure(now, RetryDelay, retryAttempt, template.RetryCount, recoveryReason: reason)
            with { CountsLeaseLoss = true };
    }
}
