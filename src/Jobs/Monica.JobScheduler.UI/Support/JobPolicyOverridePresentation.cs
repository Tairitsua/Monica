using Monica.JobScheduler.Models.Definitions;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Counts operator-owned policy fields, including explicit clears and independent schedule boundaries.</summary>
internal static class JobPolicyOverridePresentation
{
    internal static int Count(JobPolicyOverrides overrides) =>
        (overrides.DisabledOverride is not null ? 1 : 0)
        + (overrides.DisplayNameOverride is not null ? 1 : 0)
        + (overrides.DescriptionOverride is not null ? 1 : 0)
        + (overrides.MaxConcurrencyOverride is not null ? 1 : 0)
        + (overrides.RetryCountOverride is not null ? 1 : 0)
        + (overrides.MaxExecutionTimeoutOverride is not null ? 1 : 0)
        + (overrides.MaxRetainedHistoryRecords is not null ? 1 : 0)
        + (overrides.MaxRetentionDays is not null ? 1 : 0)
        + ScheduleCount(overrides);

    internal static int ScheduleCount(JobPolicyOverrides overrides) =>
        (overrides.ScheduleOverride?.CronExpression is not null ? 1 : 0)
        + (overrides.ScheduleOverride?.StartTimeUtc is not null ? 1 : 0)
        + (overrides.ScheduleOverride?.EndTimeUtc is not null ? 1 : 0);
}
