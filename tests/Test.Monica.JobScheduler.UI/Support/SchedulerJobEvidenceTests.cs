using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class SchedulerJobEvidenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Create_WhenSeveralExecutionsRunConcurrently_ShouldAttributeOverrunsOnlyToMeasuredQualifyingAttempts(bool complete)
    {
        var observed = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var definition = new JobDefinition
        {
            SchedulerScopeKey = "scope",
            OwnerKey = "owner",
            Declaration = new() { JobKey = "job", JobName = "Job", JobType = JobType.Triggered, JobArgsKey = "args" },
            Policy = new() { Overrides = new(), ConcurrencyStamp = "stamp" },
            IsPresent = true
        };
        var template = definition.CreateExecutionTemplate();
        var records = new[] { 10, 12, 14 }.Select(seconds => new JobExecutionInstance
        {
            InstanceId = $"completed-{seconds}",
            Template = template,
            State = JobExecutionState.Succeeded,
            CreatedAtUtc = observed.AddMinutes(-2),
            StartedAtUtc = observed.AddMinutes(-2),
            CompletedAtUtc = observed.AddMinutes(-2).AddSeconds(seconds)
        }).Concat(
        [
            new() { InstanceId = "long", Template = template, State = JobExecutionState.Running, CreatedAtUtc = observed.AddSeconds(-80), StartedAtUtc = observed.AddSeconds(-80) },
            new() { InstanceId = "short", Template = template, State = JobExecutionState.Running, CreatedAtUtc = observed.AddSeconds(-5), StartedAtUtc = observed.AddSeconds(-5) }
        ]);

        var evidence = SchedulerJobEvidence.Create(definition, records, observed, complete);

        Assert.Equal(complete, evidence.IsOverrun);
        if (complete) Assert.Equal("long", Assert.Single(evidence.OverrunExecutionIds));
        else Assert.Empty(evidence.OverrunExecutionIds);
    }
}
