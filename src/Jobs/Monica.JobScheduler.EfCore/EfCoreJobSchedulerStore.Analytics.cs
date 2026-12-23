using System.Data;
using Microsoft.EntityFrameworkCore;
using Monica.JobScheduler.EfCore.Entities;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.EfCore;

public sealed partial class EfCoreJobSchedulerStore
{
    /// <inheritdoc />
    public Task<JobExecutionAnalyticsSnapshot> GetExecutionAnalyticsAsync(
        string schedulerScopeKey,
        JobExecutionAnalyticsQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentNullException.ThrowIfNull(query);
        var range = query.ValidateAndNormalize();
        return ReadAsync(async (dbContext, token) =>
        {
            // Analytics compose several bounded aggregates; one read transaction keeps every panel on the same
            // database snapshot while workers concurrently advance execution state.
            await using var transaction = dbContext.Database.IsRelational()
                ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, token)
                : null;
            var snapshot = await GetExecutionAnalyticsCoreAsync(
                dbContext,
                schedulerScopeKey,
                query,
                range,
                token);
            if (transaction is not null)
            {
                await transaction.CommitAsync(token);
            }

            return snapshot;
        }, cancellationToken);
    }

    private static async Task<JobExecutionAnalyticsSnapshot> GetExecutionAnalyticsCoreAsync(
        JobSchedulerDbContext dbContext,
        string schedulerScopeKey,
        JobExecutionAnalyticsQuery query,
        JobExecutionAnalyticsRange range,
        CancellationToken cancellationToken)
    {
        var scoped = dbContext.Executions.AsNoTracking()
            .Where(item => item.SchedulerScopeKey == schedulerScopeKey);
        if (query.OwnerKey is not null)
        {
            scoped = scoped.Where(item => item.OwnerKey == query.OwnerKey);
        }
        if (query.JobKey is not null)
        {
            scoped = scoped.Where(item => item.JobKey == query.JobKey);
        }

        var startTicks = ToTicks(range.StartTimeUtc);
        var endTicks = ToTicks(range.EndTimeUtc);
        var cohortGroups = await scoped
            .Where(item => item.CreatedAtUtcTicks >= startTicks && item.CreatedAtUtcTicks < endTicks)
            .GroupBy(static item => item.State)
            .Select(static group => new AnalyticsStateCount(group.Key, group.LongCount()))
            .ToArrayAsync(cancellationToken);
        var cohortByState = cohortGroups.ToDictionary(static item => item.State, static item => item.Count);
        IReadOnlyDictionary<JobExecutionState, long> stateTotals = Enum.GetValues<JobExecutionState>()
            .ToDictionary(state => state, state => cohortByState.GetValueOrDefault(state));

        var completions = scoped.Where(item =>
            item.CompletedAtUtcTicks != null
            && item.CompletedAtUtcTicks >= startTicks
            && item.CompletedAtUtcTicks < endTicks
            && (item.State == JobExecutionState.Succeeded
                || item.State == JobExecutionState.Failed
                || item.State == JobExecutionState.Cancelled
                || item.State == JobExecutionState.Skipped));
        var (trend, scheduledExecutionCount) = await GetTrendAsync(completions, range, startTicks, cancellationToken);
        var succeededCount = trend.Sum(bucket => bucket.SucceededCount);
        var failedCount = trend.Sum(bucket => bucket.FailedCount);
        var completedTerminalCount = trend.Sum(bucket => bucket.CompletedTerminalCount);
        var executedTerminalCount = trend.Sum(bucket => bucket.ExecutedTerminalCount);
        var duration = executedTerminalCount == 0
            ? new JobExecutionDurationStatistics()
            : await GetDurationStatisticsAsync(dbContext, schedulerScopeKey, query, startTicks, endTicks, cancellationToken);
        var rankings = completedTerminalCount == 0
            ? new AnalyticsRankings([], [], [])
            : await GetJobRankingsAsync(completions, query, range, cancellationToken);

        return new JobExecutionAnalyticsSnapshot
        {
            StartTimeUtc = range.StartTimeUtc,
            EndTimeUtc = range.EndTimeUtc,
            BucketSize = query.BucketSize,
            OwnerKey = query.OwnerKey,
            JobKey = query.JobKey,
            StateTotals = stateTotals,
            CompletedTerminalCount = completedTerminalCount,
            ExecutedTerminalCount = executedTerminalCount,
            ExecutedThroughputPerHour = executedTerminalCount / (range.EndTimeUtc - range.StartTimeUtc).TotalHours,
            Reliability = JobExecutionAnalyticsMath.Ratio(succeededCount, succeededCount + failedCount),
            ScheduledExecutionCount = scheduledExecutionCount,
            Duration = duration,
            Trend = trend,
            TopJobsByVolume = rankings.Volume,
            TopJobsByFailures = rankings.Failures,
            SlowestExecutions = rankings.Slowest
        };
    }

    private static async Task<JobExecutionDurationStatistics> GetDurationStatisticsAsync(
        JobSchedulerDbContext dbContext,
        string scope,
        JobExecutionAnalyticsQuery query,
        long startTicks,
        long endTicks,
        CancellationToken cancellationToken)
    {
        var parameters = new List<object> { scope, startTicks, endTicks };
        var filter = "";
        if (query.OwnerKey is not null)
        {
            filter += " AND \"OwnerKey\" = {" + parameters.Count + "}";
            parameters.Add(query.OwnerKey);
        }
        if (query.JobKey is not null)
        {
            filter += " AND \"JobKey\" = {" + parameters.Count + "}";
            parameters.Add(query.JobKey);
        }

        // One scan and one sort compute all exact nearest-rank percentiles. Integer cross-products avoid
        // provider-dependent bigint division and keep rank boundaries exact. Only one aggregate row is transferred.
        var sql = """
            SELECT COUNT(*) AS "Count", MIN(d) AS "Minimum", MAX(d) AS "Maximum",
                   AVG(CAST(d AS double precision)) AS "Average",
                   MIN(CASE WHEN r * 100 >= n * 50 THEN d END) AS "P50",
                   MIN(CASE WHEN r * 100 >= n * 90 THEN d END) AS "P90",
                   MIN(CASE WHEN r * 100 >= n * 95 THEN d END) AS "P95",
                   MIN(CASE WHEN r * 100 >= n * 99 THEN d END) AS "P99"
            FROM (SELECT d, ROW_NUMBER() OVER (ORDER BY d) AS r, COUNT(*) OVER () AS n
                  FROM (SELECT "CompletedAtUtcTicks" - "StartedAtUtcTicks" AS d FROM
            """ + " " + TableSql<JobExecutionEntity>(dbContext) + """

                    WHERE "SchedulerScopeKey" = {0}
                      AND "CompletedAtUtcTicks" >= {1} AND "CompletedAtUtcTicks" < {2}
                      AND "StartedAtUtcTicks" IS NOT NULL AND "CompletedAtUtcTicks" >= "StartedAtUtcTicks"
                      AND "State" IN ('Succeeded', 'Failed', 'Cancelled', 'Skipped')
            """ + filter + ") measured) ranked";
        var row = await dbContext.Database.SqlQueryRaw<AnalyticsDurationRow>(sql, parameters.ToArray())
            .SingleAsync(cancellationToken);
        if (row.Count == 0) return new JobExecutionDurationStatistics();
        return new JobExecutionDurationStatistics
        {
            Count = row.Count,
            Minimum = TimeSpan.FromTicks(row.Minimum!.Value),
            Average = TimeSpan.FromTicks(checked((long)row.Average!.Value)),
            P50 = TimeSpan.FromTicks(row.P50!.Value),
            P90 = TimeSpan.FromTicks(row.P90!.Value),
            P95 = TimeSpan.FromTicks(row.P95!.Value),
            P99 = TimeSpan.FromTicks(row.P99!.Value),
            Maximum = TimeSpan.FromTicks(row.Maximum!.Value)
        };
    }

    private static async Task<(JobExecutionAnalyticsBucket[] Buckets, long ScheduledCount)> GetTrendAsync(
        IQueryable<JobExecutionEntity> completions,
        JobExecutionAnalyticsRange range,
        long startTicks,
        CancellationToken cancellationToken)
    {
        var bucketTicks = range.BucketDuration.Ticks;
        var rows = await completions
            .Select(item => new
            {
                Offset = item.CompletedAtUtcTicks!.Value - startTicks,
                item.State,
                item.Origin,
                WasExecuted = item.StartedAtUtcTicks != null
            })
            // Remove the remainder before decimal division so GaussDB returns an exact integer bucket key.
            // Casting a fractional quotient directly to bigint rounds on PostgreSQL-family servers.
            .GroupBy(item => (long)((decimal)(item.Offset - item.Offset % bucketTicks) / bucketTicks))
            .Select(static group => new AnalyticsTrendRow(
                group.Key,
                group.LongCount(item => item.State == JobExecutionState.Succeeded),
                group.LongCount(item => item.State == JobExecutionState.Failed),
                group.LongCount(item => item.State == JobExecutionState.Skipped),
                group.LongCount(item => item.State == JobExecutionState.Cancelled),
                group.LongCount(item => item.WasExecuted),
                group.LongCount(item => item.WasExecuted && item.Origin == JobExecutionOrigin.RecurringSchedule)))
            .ToArrayAsync(cancellationToken);
        return (FillTrend(range, rows), rows.Sum(row => row.ScheduledCount));
    }

    private static JobExecutionAnalyticsBucket[] FillTrend(JobExecutionAnalyticsRange range, IEnumerable<AnalyticsTrendRow> rows)
    {
        var byBucket = rows.ToDictionary(static item => item.BucketIndex);
        return Enumerable.Range(0, range.BucketCount).Select(index =>
        {
            byBucket.TryGetValue(index, out var row);
            var start = range.StartTimeUtc.AddTicks(range.BucketDuration.Ticks * index);
            return new JobExecutionAnalyticsBucket
            {
                StartTimeUtc = start,
                EndTimeUtc = Min(start.Add(range.BucketDuration), range.EndTimeUtc),
                SucceededCount = row?.SucceededCount ?? 0,
                FailedCount = row?.FailedCount ?? 0,
                SkippedCount = row?.SkippedCount ?? 0,
                CancelledCount = row?.CancelledCount ?? 0,
                ExecutedTerminalCount = row?.ExecutedTerminalCount ?? 0
            };
        }).ToArray();
    }

    private static async Task<AnalyticsRankings> GetJobRankingsAsync(
        IQueryable<JobExecutionEntity> completions, JobExecutionAnalyticsQuery query,
        JobExecutionAnalyticsRange range, CancellationToken cancellationToken)
    {
        var grouped = await completions
            .GroupBy(item => new { item.OwnerKey, item.JobKey })
            .Select(group => new AnalyticsJobRankRow
            {
                OwnerKey = group.Key.OwnerKey,
                JobKey = group.Key.JobKey,
                SucceededCount = group.LongCount(item => item.State == JobExecutionState.Succeeded),
                FailedCount = group.LongCount(item => item.State == JobExecutionState.Failed),
                SkippedCount = group.LongCount(item => item.State == JobExecutionState.Skipped),
                CancelledCount = group.LongCount(item => item.State == JobExecutionState.Cancelled),
                LatestTicks = group.Max(item => item.CompletedAtUtcTicks!.Value),
                SlowestTicks = group.Max(item => item.CompletedAtUtcTicks >= item.StartedAtUtcTicks
                    ? item.CompletedAtUtcTicks - item.StartedAtUtcTicks : null)
            }).ToListAsync(cancellationToken);

        // Rank the compact job aggregates once. Stable sorting keeps the same ordinal tie-breakers for all panels.
        var ordered = grouped.OrderBy(job => job.OwnerKey, StringComparer.Ordinal)
            .ThenBy(job => job.JobKey, StringComparer.Ordinal).ToArray();
        var volume = ordered.OrderByDescending(job => job.SucceededCount + job.FailedCount + job.SkippedCount + job.CancelledCount)
            .Take(query.TopJobLimit).ToArray();
        var failures = ordered.Where(job => job.FailedCount > 0).OrderByDescending(job => job.FailedCount)
            .Take(query.TopJobLimit).ToArray();
        var slowestJobs = ordered.Where(job => job.SlowestTicks.HasValue).OrderByDescending(job => job.SlowestTicks)
            .Take(query.SlowestExecutionLimit).ToArray();

        // A timestamp or duration may tie across jobs. Stream only identities and verify each boundary
        // against its exact owner/job pair before choosing the ordinal-smallest instance.
        var selected = volume.Concat(failures).Concat(slowestJobs).Distinct()
            .ToDictionary(job => new JobId(job.OwnerKey, job.JobKey));
        var latestTicks = volume.Concat(failures).Select(job => job.LatestTicks).Distinct().ToArray();
        var slowestTicks = slowestJobs.Select(job => job.SlowestTicks!.Value).Distinct().ToArray();
        var candidates = completions.Where(row => latestTicks.Contains(row.CompletedAtUtcTicks!.Value)
                || (row.StartedAtUtcTicks != null && slowestTicks.Contains(row.CompletedAtUtcTicks!.Value - row.StartedAtUtcTicks.Value)))
            .Select(row => new { row.OwnerKey, row.JobKey, row.InstanceId, row.CompletedAtUtcTicks, row.StartedAtUtcTicks });
        await foreach (var row in candidates.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (!selected.TryGetValue(new JobId(row.OwnerKey, row.JobKey), out var job)) continue;
            if (row.CompletedAtUtcTicks == job.LatestTicks &&
                (job.LatestId is null || string.CompareOrdinal(row.InstanceId, job.LatestId) < 0))
                job.LatestId = row.InstanceId;
            if (job.SlowestTicks is not null && row.CompletedAtUtcTicks - row.StartedAtUtcTicks == job.SlowestTicks &&
                (job.SlowestId is null || string.CompareOrdinal(row.InstanceId, job.SlowestId) < 0))
                job.SlowestId = row.InstanceId;
        }

        var ids = volume.Concat(failures).Select(job => job.LatestId!)
            .Concat(slowestJobs.Select(job => job.SlowestId!)).Distinct(StringComparer.Ordinal).ToArray();
        var winners = await completions.Where(row => ids.Contains(row.InstanceId)).Select(ExecutionSummary)
            .ToDictionaryAsync(row => row.InstanceId, cancellationToken);

        if (query.IncludeJobTrends)
        {
            // Restrict the second aggregate to the exact winning pairs, even when owners share a job key.
            var keys = volume.Concat(failures).Select(job => new JobId(job.OwnerKey, job.JobKey)).Distinct().ToArray();
            var start = ToTicks(range.StartTimeUtc);
            var width = range.BucketDuration.Ticks;
            var rows = await WhereJobIds(completions, keys)
                .Select(row => new { row.OwnerKey, row.JobKey, Offset = row.CompletedAtUtcTicks!.Value - start,
                    row.State, WasExecuted = row.StartedAtUtcTicks != null })
                .GroupBy(row => new { row.OwnerKey, row.JobKey, Index = (long)((decimal)(row.Offset - row.Offset % width) / width) })
                .Select(group => new
                {
                    group.Key.OwnerKey, group.Key.JobKey, group.Key.Index,
                    Succeeded = group.LongCount(row => row.State == JobExecutionState.Succeeded),
                    Failed = group.LongCount(row => row.State == JobExecutionState.Failed),
                    Skipped = group.LongCount(row => row.State == JobExecutionState.Skipped),
                    Cancelled = group.LongCount(row => row.State == JobExecutionState.Cancelled),
                    Executed = group.LongCount(row => row.WasExecuted)
                }).ToListAsync(cancellationToken);
            var byJob = rows.ToLookup(row => new JobId(row.OwnerKey, row.JobKey),
                row => new AnalyticsTrendRow(row.Index, row.Succeeded, row.Failed, row.Skipped, row.Cancelled, row.Executed, 0));
            foreach (var key in keys)
                selected[key].Trend = FillTrend(range, byJob[key]);
        }

        JobExecutionAnalyticsJobRank Rank(AnalyticsJobRankRow job) => new()
        {
            JobName = winners[job.LatestId!].Template.JobName,
            OwnerKey = job.OwnerKey,
            JobKey = job.JobKey,
            SucceededCount = job.SucceededCount,
            FailedCount = job.FailedCount,
            SkippedCount = job.SkippedCount,
            CancelledCount = job.CancelledCount,
            Trend = job.Trend
        };

        return new AnalyticsRankings(volume.Select(Rank).ToArray(), failures.Select(Rank).ToArray(),
            slowestJobs.Select(job => winners[job.SlowestId!]).Select(row => new JobExecutionAnalyticsSlowExecution
            {
                InstanceId = row.InstanceId,
                JobName = row.Template.JobName,
                OwnerKey = row.Template.OwnerKey,
                JobKey = row.Template.JobKey,
                State = row.State,
                StartedAtUtc = row.StartedAtUtc!.Value,
                CompletedAtUtc = row.CompletedAtUtc!.Value
            }).ToArray());
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left <= right ? left : right;

    private sealed record AnalyticsStateCount(JobExecutionState State, long Count);

    private sealed record AnalyticsRankings(
        JobExecutionAnalyticsJobRank[] Volume, JobExecutionAnalyticsJobRank[] Failures,
        JobExecutionAnalyticsSlowExecution[] Slowest);

    private sealed record AnalyticsTrendRow(
        long BucketIndex,
        long SucceededCount,
        long FailedCount,
        long SkippedCount,
        long CancelledCount,
        long ExecutedTerminalCount,
        long ScheduledCount);

    private sealed class AnalyticsJobRankRow
    {
        public JobExecutionAnalyticsBucket[] Trend { get; set; } = [];
        public required string OwnerKey { get; init; }
        public required string JobKey { get; init; }
        public long SucceededCount { get; init; }
        public long FailedCount { get; init; }
        public long SkippedCount { get; init; }
        public long CancelledCount { get; init; }
        public long LatestTicks { get; init; }
        public long? SlowestTicks { get; init; }
        public string? LatestId { get; set; }
        public string? SlowestId { get; set; }
    }

    private sealed record AnalyticsDurationRow(
        long Count, long? Minimum, long? Maximum, double? Average,
        long? P50, long? P90, long? P95, long? P99);
}
