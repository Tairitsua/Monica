using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class JobPolicyOverridePresentationTests
{
    [Fact]
    public void Count_WhenPolicyInheritsAllFields_ShouldBeZero()
    {
        Assert.Equal(0, JobPolicyOverridePresentation.Count(new()));
        Assert.Equal(0, JobPolicyOverridePresentation.Count(new() { ScheduleOverride = new() }));
    }

    [Fact]
    public void Count_WhenZeroFalseAndExplicitClearsAreSupplied_ShouldIncludeOperatorIntent()
    {
        var overrides = new JobPolicyOverrides
        {
            DisabledOverride = false,
            DescriptionOverride = new() { Value = null },
            RetryCountOverride = 0,
            MaxRetainedHistoryRecords = 0,
            ScheduleOverride = new() { StartTimeUtc = new() { Value = null } }
        };
        Assert.Equal(5, JobPolicyOverridePresentation.Count(overrides));
    }

    [Fact]
    public void Count_WhenEveryFieldIsOverridden_ShouldCountIndependentScheduleFields()
    {
        var overrides = new JobPolicyOverrides
        {
            DisabledOverride = true,
            DisplayNameOverride = "Reviewed",
            DescriptionOverride = new() { Value = "Description" },
            MaxConcurrencyOverride = 3,
            RetryCountOverride = 2,
            MaxExecutionTimeoutOverride = TimeSpan.FromMinutes(10),
            MaxRetainedHistoryRecords = 500,
            MaxRetentionDays = 30,
            ScheduleOverride = new()
            {
                CronExpression = "0 * * * *",
                StartTimeUtc = new() { Value = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) },
                EndTimeUtc = new() { Value = null }
            }
        };
        Assert.Equal(11, JobPolicyOverridePresentation.Count(overrides));
    }
}
