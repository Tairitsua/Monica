using Microsoft.AspNetCore.Components;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Shared;
using Monica.JobScheduler.UI.Support;

namespace Monica.JobScheduler.UI.Components;

/// <summary>Aligns global outcomes and bounded job rankings on the same completion intervals.</summary>
public partial class SchedulerCompletionTrend
{
    private const int INITIAL_ROWS = 6;

    /// <summary>Gets a nonempty accepted completion trend, including the requested per-job trends.</summary>
    [Parameter, EditorRequired] public JobExecutionAnalyticsSnapshot Snapshot { get; set; } = null!;

    /// <summary>Gets whether the current ranking shows volume. A failure-free window always uses volume.</summary>
    [Parameter] public bool Volume { get; set; }

    private readonly List<MatrixRow> _lanes = [];
    private readonly List<MatrixRow> _rows = [];
    private MatrixRow _row = null!;
    private int _column;
    private long _areaPeak;
    private bool _expanded, _highlight;
    private SharedPeriods? _shared;
    private bool HasFailures => Snapshot.Trend.Any(bucket => bucket.FailedCount > 0);
    private IReadOnlyList<JobExecutionAnalyticsJobRank> Ranking => Volume ? Snapshot.TopJobsByVolume : Snapshot.TopJobsByFailures;
    private JobExecutionState? RankState => Volume ? null : JobExecutionState.Failed;
    private string MetricLabel => L[Volume ? "Analytics:Trend:Total" : "Workspace:RankFailures"];
    private long Denominator => Volume ? Snapshot.CompletedTerminalCount : _lanes.Single(row => row.State == JobExecutionState.Failed).Count;
    private JobExecutionAnalyticsBucket Current => Snapshot.Trend[_column];

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        foreach (var state in JobSchedulerUiPresentation.GetOutcomes(Snapshot.Trend.Any(bucket => bucket.SkippedCount > 0)))
        {
            if (state == JobExecutionState.Cancelled && !Snapshot.Trend.Any(bucket => bucket.CancelledCount > 0))
                continue;
            _lanes.Add(BuildRow(state, null, Snapshot.Trend));
        }
        BuildRanking();
    }

    private void BuildRanking()
    {
        _rows.Clear();
        foreach (var job in Ranking.Take(_expanded ? Ranking.Count : INITIAL_ROWS))
        {
            IReadOnlyList<JobExecutionAnalyticsBucket> projection = job.Trend.Count == Snapshot.Trend.Count ? job.Trend : [];
            _rows.Add(BuildRow(RankState, job, projection));
        }
        _areaPeak = _rows.Select(row => row.Peak).DefaultIfEmpty().Max();
        _shared = Volume ? null : FindSharedPeriods(_rows);
        _highlight = false;
        SelectPeak();
    }

    // Create the exact URLs and formatted labels once per accepted grid, outside pointer and keyboard events.
    private MatrixRow BuildRow(JobExecutionState? state, JobExecutionAnalyticsJobRank? job,
        IReadOnlyList<JobExecutionAnalyticsBucket> trend)
    {
        var label = job is null ? L[$"ExecutionStates:{state}"].Value : $"{job.JobName} · {job.OwnerKey} · {MetricLabel}";
        var cells = new MatrixCell[trend.Count];
        long count = 0, peak = 0;
        var peakIndex = 0;
        for (var i = 0; i < trend.Count; i++)
        {
            var bucket = trend[i];
            var value = state switch
            {
                JobExecutionState.Succeeded => bucket.SucceededCount,
                JobExecutionState.Failed => bucket.FailedCount,
                JobExecutionState.Skipped => bucket.SkippedCount,
                JobExecutionState.Cancelled => bucket.CancelledCount,
                _ => bucket.CompletedTerminalCount
            };
            var interval = TimePresentation.FormatRange(bucket.StartTimeUtc, bucket.EndTimeUtc);
            cells[i] = new(i, value, bucket.CompletedTerminalCount > 0,
                Snapshot.Ledger(state, bucket, job), $"{interval} · {label} · {value:N0}");
            count += value;
            if (value >= peak) (peak, peakIndex) = (value, i);
        }
        return new(state, job, cells, count, peak, peakIndex);
    }

    private static SharedPeriods? FindSharedPeriods(IEnumerable<MatrixRow> rows) => rows
        .GroupBy(row => string.Join(',', row.Cells.Where(cell => cell.Value > 0).Select(cell => cell.Index)))
        .Where(group => group.Count() > 1 && group.Key.Contains(','))
        .Select(group => new SharedPeriods(group.ToHashSet(), group.First().Cells.Where(cell => cell.Value > 0)
            .Select(cell => cell.Index).ToArray()))
        .OrderByDescending(group => group.Jobs.Count)
        .ThenByDescending(group => group.Periods.Length)
        .FirstOrDefault();

    private bool IsPeer(MatrixRow row) => _highlight && _shared is { } group &&
        (row.Job is null ? row.State == JobExecutionState.Failed : group.Jobs.Contains(row));

    private void ToggleRows()
    {
        _expanded = !_expanded;
        BuildRanking();
    }

    private void ToggleHighlight()
    {
        _highlight = !_highlight;
        if (_highlight) Select(_lanes.Single(row => row.State == JobExecutionState.Failed), _shared!.Periods[^1]);
        else SelectPeak();
    }

    private void SelectPeak()
    {
        if (!Volume)
        {
            var failed = _lanes.Single(row => row.State == JobExecutionState.Failed);
            Select(failed, failed.PeakIndex);
            return;
        }

        var index = Enumerable.Range(0, Snapshot.Trend.Count).Reverse().MaxBy(i => Snapshot.Trend[i].CompletedTerminalCount);
        Select(_lanes.MaxBy(row => row.Cells[index].Value)!, index);
    }

    private void Select(MatrixRow row, int index) => (_row, _column) = (row, index);
    private void SetRank(bool volume) =>
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("rank", volume ? "volume" : null), replace: true);

    private sealed record MatrixCell(int Index, long Value, bool Completed, string Href, string Label);
    private sealed record MatrixRow(JobExecutionState? State, JobExecutionAnalyticsJobRank? Job, MatrixCell[] Cells,
        long Count, long Peak, int PeakIndex);
    private sealed record SharedPeriods(HashSet<MatrixRow> Jobs, int[] Periods);
}
