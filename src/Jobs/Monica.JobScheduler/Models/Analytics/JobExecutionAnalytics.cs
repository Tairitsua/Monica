using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.Models.Analytics;

/// <summary>
/// Selects the fixed UTC interval used to aggregate an execution analytics trend.
/// </summary>
public enum JobExecutionAnalyticsBucketSize
{
    /// <summary>
    /// Aggregates completions into consecutive one-hour intervals.
    /// </summary>
    Hour,

    /// <summary>
    /// Aggregates completions into consecutive 24-hour intervals.
    /// </summary>
    Day
}

/// <summary>
/// Defines one bounded scheduler analytics query.
/// </summary>
/// <remarks>
/// The range uses an inclusive start and exclusive end. Hourly queries may cover at most 31 days and daily queries
/// may cover at most 366 days, which keeps every returned trend finite even when the durable execution history is
/// much larger. All aggregation intervals are fixed UTC intervals; they do not change length across daylight-saving
/// transitions.
/// </remarks>
public sealed record JobExecutionAnalyticsQuery
{
    /// <summary>
    /// Gets the maximum number of jobs returned by each ranking.
    /// </summary>
    public const int MAX_TOP_JOB_COUNT = 20;

    /// <summary>
    /// Gets the maximum number of slow executions returned by one query.
    /// </summary>
    public const int MAX_SLOWEST_EXECUTION_COUNT = 50;

    /// <summary>
    /// Gets the inclusive UTC range start.
    /// </summary>
    public required DateTimeOffset StartTimeUtc { get; init; }

    /// <summary>
    /// Gets the exclusive UTC range end.
    /// </summary>
    public required DateTimeOffset EndTimeUtc { get; init; }

    /// <summary>
    /// Gets the fixed UTC trend interval.
    /// </summary>
    public JobExecutionAnalyticsBucketSize BucketSize { get; init; } = JobExecutionAnalyticsBucketSize.Hour;

    /// <summary>
    /// Gets an optional exact owner filter. When omitted, every owner in the scheduler scope is aggregated.
    /// </summary>
    public string? OwnerKey { get; init; }

    /// <summary>
    /// Gets an optional exact logical job key. When omitted, the complete filtered scope is aggregated.
    /// </summary>
    public string? JobKey { get; init; }

    /// <summary>
    /// Gets the maximum number of entries in each volume and failure ranking.
    /// </summary>
    public int TopJobLimit { get; init; } = 8;

    /// <summary>
    /// Gets whether ranked jobs include completion buckets aligned with the overall trend.
    /// Disabled by default to avoid a separate grouped read when only totals are needed.
    /// </summary>
    public bool IncludeJobTrends { get; init; }

    /// <summary>
    /// Gets the maximum number of exact owner/job pairs represented by their longest measured completion.
    /// </summary>
    public int SlowestExecutionLimit { get; init; } = 10;

    internal JobExecutionAnalyticsRange ValidateAndNormalize()
    {
        if (!Enum.IsDefined(BucketSize))
        {
            throw new ArgumentOutOfRangeException(nameof(BucketSize), BucketSize, "Analytics bucket size is not supported.");
        }

        if (OwnerKey is not null)
        {
            JobSchedulerIdentity.ValidateStandard(OwnerKey, nameof(OwnerKey));
        }

        if (JobKey is not null)
        {
            JobSchedulerIdentity.ValidateJobKey(JobKey, nameof(JobKey));
        }

        if (TopJobLimit is < 1 or > MAX_TOP_JOB_COUNT)
        {
            throw new ArgumentOutOfRangeException(
                nameof(TopJobLimit),
                TopJobLimit,
                $"Top-job limit must be between 1 and {MAX_TOP_JOB_COUNT}.");
        }

        if (SlowestExecutionLimit is < 1 or > MAX_SLOWEST_EXECUTION_COUNT)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SlowestExecutionLimit),
                SlowestExecutionLimit,
                $"Slowest-execution limit must be between 1 and {MAX_SLOWEST_EXECUTION_COUNT}.");
        }

        var start = StartTimeUtc.ToUniversalTime();
        var end = EndTimeUtc.ToUniversalTime();
        if (end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(EndTimeUtc), EndTimeUtc, "Analytics range end must be after its start.");
        }

        var bucketDuration = BucketSize == JobExecutionAnalyticsBucketSize.Hour
            ? TimeSpan.FromHours(1)
            : TimeSpan.FromDays(1);
        var maxDuration = BucketSize == JobExecutionAnalyticsBucketSize.Hour
            ? TimeSpan.FromDays(31)
            : TimeSpan.FromDays(366);
        var duration = end - start;
        if (duration > maxDuration)
        {
            throw new ArgumentOutOfRangeException(
                nameof(EndTimeUtc),
                EndTimeUtc,
                $"{BucketSize} analytics may cover at most {maxDuration.TotalDays:0} days.");
        }

        var bucketCount = checked((int)Math.Ceiling(duration.Ticks / (double)bucketDuration.Ticks));
        return new JobExecutionAnalyticsRange(start, end, bucketDuration, bucketCount);
    }
}

/// <summary>
/// Contains bounded execution analytics for one scheduler scope and time range.
/// </summary>
/// <remarks>
/// <see cref="StateTotals"/> describes the cohort created in the requested range, including work that remains queued
/// or running. Reliability, recurring-schedule fulfillment, throughput, trend, duration, ranking, and slow-execution
/// metrics instead describe executions completed in that range. This deliberate split answers both “what entered the
/// scheduler?” and “what work finished?” without excluding long-running work that began before the range.
/// </remarks>
public sealed record JobExecutionAnalyticsSnapshot
{
    /// <summary>
    /// Gets the inclusive normalized UTC range start.
    /// </summary>
    public DateTimeOffset StartTimeUtc { get; init; }

    /// <summary>
    /// Gets the exclusive normalized UTC range end.
    /// </summary>
    public DateTimeOffset EndTimeUtc { get; init; }

    /// <summary>
    /// Gets the trend interval selected by the query.
    /// </summary>
    public JobExecutionAnalyticsBucketSize BucketSize { get; init; }

    /// <summary>
    /// Gets the optional exact owner selected by the query.
    /// </summary>
    public string? OwnerKey { get; init; }

    /// <summary>
    /// Gets the optional exact job key selected by the query.
    /// </summary>
    public string? JobKey { get; init; }

    /// <summary>
    /// Gets counts by current state for executions created in the requested range. Every defined state is present.
    /// </summary>
    public required IReadOnlyDictionary<JobExecutionState, long> StateTotals { get; init; }

    /// <summary>
    /// Gets the number of all terminal dispositions completed in the range, including skipped and cancelled work.
    /// </summary>
    public long CompletedTerminalCount { get; init; }

    /// <summary>
    /// Gets the number of terminal executions that started an attempt and completed in the range.
    /// </summary>
    public long ExecutedTerminalCount { get; init; }

    /// <summary>
    /// Gets executed terminal completions per hour across the requested range.
    /// </summary>
    public double ExecutedThroughputPerHour { get; init; }

    /// <summary>
    /// Gets successful completions divided by successful plus failed completions. Returns zero with no decided runs.
    /// </summary>
    public double Reliability { get; init; }

    /// <summary>
    /// Counts automatic runs that reached a terminal state in this window after starting.
    /// Includes cancellations after dispatch. Excludes capacity skips, run-now requests and cancellations before the first start.
    /// </summary>
    public long ScheduledExecutionCount { get; init; }

    /// <summary>
    /// Gets recorded elapsed-duration statistics for measured executions completed in the range.
    /// The retained start-to-completion interval can include retry waiting; it is not CPU or summed attempt time.
    /// </summary>
    public required JobExecutionDurationStatistics Duration { get; init; }

    /// <summary>
    /// Gets every consecutive trend bucket, including empty buckets.
    /// </summary>
    public required IReadOnlyList<JobExecutionAnalyticsBucket> Trend { get; init; }

    /// <summary>
    /// Gets the bounded terminal-volume ranking.
    /// </summary>
    public required IReadOnlyList<JobExecutionAnalyticsJobRank> TopJobsByVolume { get; init; }

    /// <summary>
    /// Gets the bounded failed-completion ranking. Jobs without failures are omitted.
    /// </summary>
    public required IReadOnlyList<JobExecutionAnalyticsJobRank> TopJobsByFailures { get; init; }

    /// <summary>
    /// Gets the bounded longest measured completions with at most one execution per exact owner/job pair.
    /// Equal maximum durations select the ordinal-smallest instance ID before the global limit is applied.
    /// </summary>
    public required IReadOnlyList<JobExecutionAnalyticsSlowExecution> SlowestExecutions { get; init; }
}

/// <summary>
/// Describes one fixed UTC completion interval in an analytics trend.
/// </summary>
public sealed record JobExecutionAnalyticsBucket
{
    /// <summary>
    /// Gets the inclusive bucket start.
    /// </summary>
    public DateTimeOffset StartTimeUtc { get; init; }

    /// <summary>
    /// Gets the exclusive bucket end, capped by the query end.
    /// </summary>
    public DateTimeOffset EndTimeUtc { get; init; }

    /// <summary>
    /// Gets successful completions.
    /// </summary>
    public long SucceededCount { get; init; }

    /// <summary>
    /// Gets failed completions.
    /// </summary>
    public long FailedCount { get; init; }

    /// <summary>
    /// Gets skipped completions.
    /// </summary>
    public long SkippedCount { get; init; }

    /// <summary>
    /// Gets cancelled completions.
    /// </summary>
    public long CancelledCount { get; init; }

    /// <summary>
    /// Gets the number of terminal executions that started an attempt.
    /// </summary>
    public long ExecutedTerminalCount { get; init; }

    /// <summary>
    /// Gets all terminal dispositions in the bucket.
    /// </summary>
    public long CompletedTerminalCount => SucceededCount + FailedCount + SkippedCount + CancelledCount;
}

/// <summary>
/// Describes recorded elapsed-duration distribution using <c>CompletedAtUtc - StartedAtUtc</c>.
/// Only nonnegative measured terminal intervals participate. Retained starts can include retry waiting;
/// these values are neither CPU time nor the sum of individual attempt durations.
/// </summary>
public sealed record JobExecutionDurationStatistics
{
    /// <summary>
    /// Gets the number of nonnegative measured terminal start-to-completion intervals in the distribution.
    /// </summary>
    public long Count { get; init; }

    /// <summary>
    /// Gets the shortest duration, or <see langword="null"/> when no qualifying measured completion exists.
    /// </summary>
    public TimeSpan? Minimum { get; init; }

    /// <summary>
    /// Gets the arithmetic mean duration, or <see langword="null"/> when the distribution is empty.
    /// </summary>
    public TimeSpan? Average { get; init; }

    /// <summary>
    /// Gets the nearest-rank 50th percentile duration.
    /// </summary>
    public TimeSpan? P50 { get; init; }

    /// <summary>
    /// Gets the nearest-rank 90th percentile duration.
    /// </summary>
    public TimeSpan? P90 { get; init; }

    /// <summary>
    /// Gets the nearest-rank 95th percentile duration.
    /// </summary>
    public TimeSpan? P95 { get; init; }

    /// <summary>
    /// Gets the nearest-rank 99th percentile duration.
    /// </summary>
    public TimeSpan? P99 { get; init; }

    /// <summary>
    /// Gets the longest duration, or <see langword="null"/> when no qualifying measured completion exists.
    /// </summary>
    public TimeSpan? Maximum { get; init; }
}

/// <summary>
/// Describes one job's terminal dispositions within an analytics range.
/// </summary>
public sealed record JobExecutionAnalyticsJobRank
{
    /// <summary>
    /// Gets the immutable user-facing job name captured by the most recently completed execution in this range.
    /// </summary>
    /// <remarks>
    /// Ranking identity is the owner and job-key pair, so a display-name change does not split one owner-scoped job
    /// into multiple rows.
    /// </remarks>
    public required string JobName { get; init; }

    /// <summary>
    /// Gets the completion buckets for this owner and job, including empty intervals.
    /// Empty unless <see cref="JobExecutionAnalyticsQuery.IncludeJobTrends"/> was requested.
    /// </summary>
    public IReadOnlyList<JobExecutionAnalyticsBucket> Trend { get; init; } = [];

    /// <summary>
    /// Gets the stable owner identity of the ranked job.
    /// </summary>
    public required string OwnerKey { get; init; }

    /// <summary>
    /// Gets the owner-scoped logical job key.
    /// </summary>
    public required string JobKey { get; init; }

    /// <summary>
    /// Gets successful completions.
    /// </summary>
    public long SucceededCount { get; init; }

    /// <summary>
    /// Gets failed completions.
    /// </summary>
    public long FailedCount { get; init; }

    /// <summary>
    /// Gets skipped completions.
    /// </summary>
    public long SkippedCount { get; init; }

    /// <summary>
    /// Gets cancelled completions.
    /// </summary>
    public long CancelledCount { get; init; }

    /// <summary>
    /// Gets all terminal dispositions.
    /// </summary>
    public long CompletedTerminalCount => SucceededCount + FailedCount + SkippedCount + CancelledCount;

    /// <summary>
    /// Gets successful completions divided by successful plus failed completions.
    /// </summary>
    public double Reliability => JobExecutionAnalyticsMath.Ratio(SucceededCount, SucceededCount + FailedCount);

}

/// <summary>
/// Describes one exact owner-scoped job's longest measured completion in an analytics range.
/// </summary>
public sealed record JobExecutionAnalyticsSlowExecution
{
    /// <summary>
    /// Gets the execution identifier.
    /// </summary>
    public required string InstanceId { get; init; }

    /// <summary>
    /// Gets the immutable user-facing job name captured by this execution.
    /// </summary>
    public required string JobName { get; init; }

    /// <summary>
    /// Gets the stable owner identity of the job.
    /// </summary>
    public required string OwnerKey { get; init; }

    /// <summary>
    /// Gets the owner-scoped logical job key.
    /// </summary>
    public required string JobKey { get; init; }

    /// <summary>
    /// Gets the terminal state.
    /// </summary>
    public JobExecutionState State { get; init; }

    /// <summary>
    /// Gets the retained execution start used by this measured interval.
    /// </summary>
    public DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>
    /// Gets the durable terminal completion used by this measured interval.
    /// </summary>
    public DateTimeOffset CompletedAtUtc { get; init; }

    /// <summary>
    /// Gets the retained start-to-completion elapsed interval, which can include retry waiting.
    /// </summary>
    public TimeSpan Duration => CompletedAtUtc - StartedAtUtc;
}

internal readonly record struct JobExecutionAnalyticsRange(
    DateTimeOffset StartTimeUtc,
    DateTimeOffset EndTimeUtc,
    TimeSpan BucketDuration,
    int BucketCount);

internal static class JobExecutionAnalyticsMath
{
    internal static double Ratio(long numerator, long denominator) =>
        denominator == 0 ? 0D : numerator / (double)denominator;
}
