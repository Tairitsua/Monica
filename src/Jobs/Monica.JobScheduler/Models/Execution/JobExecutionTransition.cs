using Microsoft.Extensions.Logging;

namespace Monica.JobScheduler.Models.Execution;

/// <summary>
/// Describes the durable changes decided before a store releases a gate or mutates a lease.
/// Only a requeue replaces the claim time. All other transitions complete the execution.
/// </summary>
internal readonly record struct JobExecutionTransition(
    JobExecutionState NewState,
    string HistoryMessage,
    DateTimeOffset? AvailableAtUtc = null,
    LogLevel HistoryLogLevel = LogLevel.Information,
    bool ConsumesRetryAttempt = false,
    bool CountsLeaseLoss = false)
{
    // Worker failures and over-budget lease losses consume the same captured retry policy.
    internal static JobExecutionTransition Failure(
        DateTimeOffset now,
        TimeSpan retryDelay,
        int retryAttempt,
        int retryCount,
        string? message = null,
        string? recoveryReason = null)
    {
        var failure = retryAttempt + 1;
        if (failure <= retryCount)
        {
            return new(JobExecutionState.Queued,
                message ?? $"{recoveryReason ?? "Execution failed"}; retry {failure} queued",
                now + retryDelay, LogLevel.Warning, ConsumesRetryAttempt: true);
        }

        return new(JobExecutionState.Failed,
            message ?? recoveryReason ?? "Execution failed and exhausted its retries",
            HistoryLogLevel: LogLevel.Error, ConsumesRetryAttempt: true);
    }

    // The caller has established that the execution exists and is nonterminal. Repeated cooperative
    // requests retain the first timestamp and reason without appending more history.
    internal static (JobCancellationStatus Status, string? Message) RequestCancellation(
        JobExecutionState state,
        DateTimeOffset? leaseExpiresAtUtc,
        bool alreadyRequested,
        DateTimeOffset now,
        string? reason)
    {
        var message = string.IsNullOrWhiteSpace(reason) ? "Cancellation requested" : reason;
        return state == JobExecutionState.Running && leaseExpiresAtUtc > now
            ? (JobCancellationStatus.CancellationRequested, alreadyRequested ? null : message)
            : (JobCancellationStatus.Cancelled, message);
    }
}
