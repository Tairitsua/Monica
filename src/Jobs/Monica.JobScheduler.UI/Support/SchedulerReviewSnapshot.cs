using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.UI.Support;

/// <summary>One accepted set of execution, completion and capacity evidence for the scheduler review.</summary>
/// <remarks>The overview owns the lifetime of this projection. Hover and keyboard selection never issue a store read.</remarks>
public sealed class SchedulerReviewSnapshot
{
    internal SchedulerReviewSnapshot(IReadOnlyList<SchedulerJobEvidence> jobs, int definitionTotal,
        SchedulerExecutionSample sample, JobExecutionAnalyticsSnapshot analytics, JobQueueCounts queue, int activeTotal,
        IReadOnlyList<JobExecutionSummary> active)
    {
        Analytics = analytics;
        Sample = sample;
        DefinitionTotal = definitionTotal;
        ActiveTotal = activeTotal;
        Active = active;
        Queue = queue;
        Jobs = jobs;
        var present = jobs.Where(job => job.Definition.IsPresent).ToArray();
        var eligible = present.Where(job => !job.Definition.IsDisabled).ToArray();
        Population = eligible.Length;
        Attention = eligible.Where(job => job.NeedsAttention).ToArray();
        Rows = new(StringComparer.Ordinal)
        {
            ["attention"] = Attention,
            ["failing"] = Attention.Where(job => job.FailureStreak > 0).ToArray(),
            ["flaky"] = Attention.Where(job => job.IsIntermittent).ToArray(),
            ["long"] = Attention.Where(job => job.IsOverrun).ToArray(),
            ["unknown"] = eligible.Where(job => !job.NeedsAttention && !job.IsAssessed).ToArray(),
            ["active"] = eligible.Where(job => job.Records.Count > 0)
                .OrderByDescending(job => job.Records[0].CreatedAtUtc).ToArray()
        };
        Capacity = present.Where(job => job.HadCapacitySkip(analytics.StartTimeUtc, analytics.EndTimeUtc))
            .OrderByDescending(job => job.Definition.LastSkippedAtUtc).ToArray();
        Carried = jobs.Sum(job => job.Records.Count(record => record.CreatedAtUtc < analytics.StartTimeUtc));
        Succeeded = analytics.Trend.Sum(bucket => bucket.SucceededCount);
        Failed = analytics.Trend.Sum(bucket => bucket.FailedCount);
        Cancelled = analytics.Trend.Sum(bucket => bucket.CancelledCount);
        Skipped = analytics.Trend.Sum(bucket => bucket.SkippedCount);
    }

    internal JobExecutionAnalyticsSnapshot Analytics { get; }
    internal SchedulerExecutionSample Sample { get; }
    internal int DefinitionTotal { get; }
    internal IReadOnlyList<SchedulerJobEvidence> Jobs { get; }
    internal int Loaded => Jobs.Count;
    internal int ActiveTotal { get; }
    internal JobQueueCounts Queue { get; }
    internal IReadOnlyList<JobExecutionSummary> Active { get; }
    internal int ActiveRead => Active.Count;
    internal bool IsLimited => Loaded < DefinitionTotal || Sample.IsTruncated || ActiveRead < ActiveTotal;
    internal int Population { get; }
    internal int Carried { get; }
    internal SchedulerJobEvidence[] Attention { get; }
    internal SchedulerJobEvidence[] Capacity { get; }
    internal Dictionary<string, SchedulerJobEvidence[]> Rows { get; }
    internal long Succeeded { get; }
    internal long Failed { get; }
    internal long Cancelled { get; }
    internal long Skipped { get; }
}
