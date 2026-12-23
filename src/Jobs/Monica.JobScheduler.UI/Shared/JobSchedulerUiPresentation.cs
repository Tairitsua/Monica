using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;

namespace Monica.JobScheduler.UI.Shared;

/// <summary>
/// Centralizes small, theme-aware scheduler presentation mappings shared by UI components.
/// </summary>
internal static class JobSchedulerUiPresentation
{
    private static readonly JobExecutionState[] Outcomes =
        [JobExecutionState.Succeeded, JobExecutionState.Failed, JobExecutionState.Cancelled];

    private static readonly JobExecutionState[] OutcomesWithSkips = [.. Outcomes, JobExecutionState.Skipped];

    // Capacity skips no longer create executions. Older ledgers can still contain them.
    internal static IReadOnlyList<JobExecutionState> GetOutcomes(bool hasSkipped) =>
        hasSkipped ? OutcomesWithSkips : Outcomes;

    internal static string GetStateTone(JobExecutionState state) => state switch
    {
        JobExecutionState.Queued => "default",
        JobExecutionState.Running => "info",
        JobExecutionState.Succeeded => "success",
        JobExecutionState.Failed => "error",
        JobExecutionState.Cancelled => "secondary",
        JobExecutionState.Skipped => "warning",
        _ => "default"
    };

    internal static bool HasSuspensionReason(
        JobRecurringScheduleSuspensionReason reasons,
        JobRecurringScheduleSuspensionReason reason) => (reasons & reason) != 0;

    internal static bool IsOperatorPaused(JobOperationalSummary summary) =>
        HasSuspensionReason(summary.SuspensionReasons, JobRecurringScheduleSuspensionReason.OperatorPolicy);

    internal static bool IsManualSuppressed(JobOperationalSummary summary) =>
        HasSuspensionReason(summary.SuspensionReasons, JobRecurringScheduleSuspensionReason.Manual);

    internal static bool IsManualOnlySuppressed(JobOperationalSummary summary) =>
        IsManualSuppressed(summary) && !IsOperatorPaused(summary);

    internal static JobRecurringScheduleSuspensionReason SetOperatorPolicySuspension(
        JobRecurringScheduleSuspensionReason reasons,
        bool isSuspended) => isSuspended
        ? reasons | JobRecurringScheduleSuspensionReason.OperatorPolicy
        : reasons & ~JobRecurringScheduleSuspensionReason.OperatorPolicy;

    internal static string ShortIdentity(string? value, int length = 12)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= length)
        {
            return value ?? "—";
        }

        return value[..length];
    }

    internal static string GetJobKeyLabel(string jobKey) => jobKey.Split('.').LastOrDefault() ?? jobKey;

    internal static string GetJobDisplayName(JobExecutionTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return string.IsNullOrWhiteSpace(template.JobName)
            ? GetJobKeyLabel(template.JobKey)
            : template.JobName;
    }
}
