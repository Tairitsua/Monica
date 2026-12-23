using AwesomeAssertions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Shared;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Shared;

public sealed class JobSchedulerUiPresentationTests
{
    [Theory]
    [InlineData(JobExecutionState.Succeeded, "success")]
    [InlineData(JobExecutionState.Failed, "error")]
    [InlineData(JobExecutionState.Cancelled, "secondary")]
    [InlineData(JobExecutionState.Skipped, "warning")]
    public void GetStateTone_ShouldDescribeExecutionOutcome(JobExecutionState state, string expected)
    {
        JobSchedulerUiPresentation.GetStateTone(state).Should().Be(expected);
    }

    [Fact]
    public void GetOutcomes_ShouldIncludeCancellationsAndOnlyShowRecordedSkips()
    {
        var outcomes = JobSchedulerUiPresentation.GetOutcomes(hasSkipped: false);
        outcomes.Should().Equal(JobExecutionState.Succeeded, JobExecutionState.Failed, JobExecutionState.Cancelled);
        JobSchedulerUiPresentation.GetOutcomes(hasSkipped: true).Should().Equal(outcomes.Append(JobExecutionState.Skipped));
    }

    [Fact]
    public void ShortIdentity_ShouldBoundDiagnosticIdentityWithoutChangingShortValues()
    {
        JobSchedulerUiPresentation.ShortIdentity("short").Should().Be("short");
        JobSchedulerUiPresentation.ShortIdentity("1234567890123456", 8).Should().Be("12345678");
        JobSchedulerUiPresentation.ShortIdentity(null).Should().Be("—");
    }

    [Theory]
    [InlineData("owner.namespace.job", "job")]
    [InlineData("job", "job")]
    [InlineData("owner.", "")]
    public void GetJobKeyLabel_ShouldUseTheFinalKeySegment(string jobKey, string expected)
    {
        JobSchedulerUiPresentation.GetJobKeyLabel(jobKey).Should().Be(expected);
    }
}
