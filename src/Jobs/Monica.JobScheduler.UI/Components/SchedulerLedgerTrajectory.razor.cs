using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.Core.Results;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Shared;
using Monica.JobScheduler.UI.Support;
using Monica.Modules;
using Monica.UI.Hosting;

namespace Monica.JobScheduler.UI.Components;

/// <summary>Presents the selected union over exact, state-independent distribution counts.</summary>
public partial class SchedulerLedgerTrajectory
{
    [Inject] private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;

    /// <summary>Gets the accepted list query, including exact owner and job identities.</summary>
    [Parameter, EditorRequired] public JobExecutionQuery Query { get; set; } = null!;
    /// <summary>Gets when the accepted list was observed, used for running examples.</summary>
    [Parameter] public DateTimeOffset ObservedAtUtc { get; set; }
    /// <summary>Gets all matching records across the table pages.</summary>
    [Parameter] public int TotalCount { get; set; }
    /// <summary>Gets the accepted page used for an immediate example without issuing more reads.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<JobExecutionSummary> PageRecords { get; set; } = [];
    /// <summary>Opens the shared execution inspector for the selected record.</summary>
    [Parameter] public EventCallback<JobExecutionSummary> InspectRequested { get; set; }
    /// <summary>Toggles one state without changing the query identity or interval.</summary>
    [Parameter] public EventCallback<JobExecutionState> StateSelected { get; set; }
    /// <summary>Clears only the state selection.</summary>
    [Parameter] public EventCallback AllStatesSelected { get; set; }
    /// <summary>Restores the recorded-time basis for states lacking a completion.</summary>
    [Parameter] public EventCallback RecordedTimeSelected { get; set; }

    private static readonly JobExecutionState[] StateOrder = [JobExecutionState.Succeeded, JobExecutionState.Failed,
        JobExecutionState.Skipped, JobExecutionState.Running, JobExecutionState.Queued, JobExecutionState.Cancelled];
    private readonly OperationLifetime _lifetime = new();
    private JobExecutionQuery? _accepted;
    private JobExecutionDistribution? _distribution;
    private string? _error;
    private int _version, _selected, _initial;
    private (string Position, string Label)[] _ticks = [];
    private string? _tickClass;
    private string[] _edges = [];
    private Lane[] _available = [], _visible = [];
    private long[] _totals = [];
    private string[] _labels = [];
    private int[] _failures = [];
    private long MatchingCount { get; set; }
    private bool Filtered => Query.States is { Count: > 0 };
    private bool NoClock => Filtered && _visible.All(lane => Unavailable(lane.State));
    private bool IsSelected(JobExecutionState state) => Query.States?.Contains(state) == true;
    private bool Unavailable(JobExecutionState state) =>
        _distribution?.UsesCompletionTime == true && state is JobExecutionState.Queued or JobExecutionState.Running;

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        if (_lifetime.IsRetired || ReferenceEquals(Query, _accepted)) return;
        _accepted = Query;
        var query = Query;
        var version = ++_version;
        _distribution = null;
        _error = null;
        try
        {
            await _lifetime.RunAsync(async token =>
            {
                if (!(await Access.EvaluateAsync(JobSchedulerPermissions.View, ct: token)).IsAllowed)
                {
                    _lifetime.TryApply(() => { if (version == _version) _error = L["Access:DeniedDescription"]; });
                    return;
                }
                var result = await Facade.GetExecutionDistributionAsync(query, BucketCount(query), token);
                token.ThrowIfCancellationRequested();
                if (result.IsFailure() || result.Data is not { } distribution)
                    throw new InvalidOperationException(result.DisplayMessage(L) ?? L["Executions:SnapshotUnavailable"].Value);
                _lifetime.TryApply(() => { if (version == _version) Accept(distribution); });
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired) { }
        catch (Exception exception)
        {
            _lifetime.TryApply(() => { if (version == _version) _error = exception.Message; });
        }
    }

    private static int BucketCount(JobExecutionQuery query)
    {
        var start = query.CompletedAfterUtc ?? query.CreatedAfterUtc;
        var end = query.CompletedBeforeUtc ?? query.CreatedBeforeUtc;
        if (start is null || end is null || start == DateTimeOffset.MinValue) return 96;
        var span = (end.Value - start.Value).TotalSeconds;
        return span switch
        {
            <= 100 => Math.Max(1, (int)Math.Ceiling(span)),
            <= 3600 => 60,
            <= 86400 => 96,
            <= 604800 => 84,
            _ => 60
        };
    }

    private void Accept(JobExecutionDistribution capture)
    {
        _distribution = capture;
        var states = StateOrder.Where(state => state != JobExecutionState.Skipped ||
            capture.StateTotals[state] > 0 || IsSelected(state)).ToArray();
        var height = (Filtered ? 212 : 192) / states.Count(state => !Filtered || IsSelected(state));
        _available = states.Select(state => new Lane(state, capture.StateTotals[state],
            capture.Buckets.Max(bucket => bucket.Counts[state]), Math.Max(height, state switch
            {
                JobExecutionState.Succeeded => 70,
                JobExecutionState.Failed => 58,
                JobExecutionState.Skipped => 51,
                _ => 40
            }))).ToArray();
        _visible = _available.Where(lane => !Filtered || IsSelected(lane.State)).ToArray();
        MatchingCount = _visible.Sum(lane => lane.Total);
        _totals = capture.Buckets.Select(bucket => _visible.Sum(lane => bucket.Counts[lane.State])).ToArray();
        _labels = capture.Buckets.Select((bucket, index) => Label(bucket, _totals[index])).ToArray();
        var span = capture.EndTimeUtc - capture.StartTimeUtc;
        _ticks = Ticks(capture.StartTimeUtc, span).ToArray();
        _tickClass = _ticks.Select(tick => tick.Label.Length).DefaultIfEmpty().Max() switch
        {
            <= 5 => "is-compact",
            > 8 => "is-wide",
            _ => null
        };
        var sameDay = TimePresentation.SameDisplayDay(capture.StartTimeUtc, capture.EndTimeUtc);
        _edges = capture.Buckets.Select(bucket => bucket.StartTimeUtc).Append(capture.EndTimeUtc)
            .Select(at => !sameDay
                ? TimePresentation.FormatTimestamp(at)
                : span.TotalSeconds < capture.Buckets.Count
                    ? TimePresentation.FormatExecutionClock(at)
                    : TimePresentation.FormatClock(at)).ToArray();
        var indices = Enumerable.Range(0, capture.Buckets.Count);
        _failures = !Filtered || IsSelected(JobExecutionState.Failed)
            ? indices.Where(index => capture.Buckets[index].Counts[JobExecutionState.Failed] > 0).ToArray() : [];
        var priority = ExecutionBucketInspector.StatePriority
            .Where(state => state != JobExecutionState.Succeeded)
            .FirstOrDefault(state => _visible.Any(lane => lane.State == state && lane.Total > 0), JobExecutionState.Succeeded);
        _initial = indices.Reverse().MaxBy(index => priority == JobExecutionState.Succeeded
            ? _totals[index] : capture.Buckets[index].Counts[priority]);
        Pin(_initial);
    }

    private string Label(JobExecutionDistributionBucket bucket, long total)
    {
        var counts = _visible.Where(lane => bucket.Counts[lane.State] > 0)
            .Select(lane => $"{L[$"ExecutionStates:{lane.State}"]} {bucket.Counts[lane.State]:N0}");
        return string.Join(" · ", counts.Prepend(L["Workspace:DistributionBucket", Interval(bucket), total.ToString("N0")].Value));
    }

    private void Pin(int index) => _selected = index;

    private void Activate(int index)
    {
        if (_selected == index) Zoom((index, index));
        else Pin(index);
    }

    private void Zoom((int First, int Last) selection)
    {
        if (_distribution is not { } capture || selection.First == 0 && selection.Last == capture.Buckets.Count - 1) return;
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["from"] = capture.Buckets[selection.First].StartTimeUtc.ToString("O"),
            ["to"] = capture.Buckets[selection.Last].EndTimeUtc.ToString("O"),
            ["fromDay"] = null, ["toDay"] = null, ["page"] = null, ["instanceId"] = null
        }));
    }

    private string Exact(DateTimeOffset start, DateTimeOffset end) =>
        $"[{TimePresentation.FormatExecutionTimestamp(start)}, {TimePresentation.FormatExecutionTimestamp(end)})";
    private string Interval(JobExecutionDistributionBucket bucket) => bucket.EndTimeUtc - bucket.StartTimeUtc < TimeSpan.FromSeconds(1)
        ? Exact(bucket.StartTimeUtc, bucket.EndTimeUtc)
        : TimePresentation.FormatRange(bucket.StartTimeUtc, bucket.EndTimeUtc);

    // Align guides to the clock rather than moving the actual half-open bucket boundaries.
    private IEnumerable<(string Position, string Label)> Ticks(DateTimeOffset start, TimeSpan span)
    {
        long[] seconds = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400, 172800, 432000];
        // The exclusive end can be one tick beyond a rolling preset. Keep the same clock divisions.
        var wholeSeconds = span.Ticks / TimeSpan.TicksPerSecond;
        var step = wholeSeconds < 8 ? 0 : seconds.FirstOrDefault(value => value * 8 >= wholeSeconds);
        var stride = step == 0 ? Math.Max(1, span.Ticks / 6) : step * TimeSpan.TicksPerSecond;
        var first = step == 0 ? stride : stride - start.UtcTicks % stride;
        for (var offset = first; offset < span.Ticks; offset += stride)
        {
            var fraction = (double)offset / span.Ticks;
            if (fraction is < .04 or > .96) continue;
            yield return (FormattableString.Invariant($"{fraction * 100:0.###}%"),
                TimePresentation.FormatPlotTime(start.AddTicks(offset), span));
        }
    }

    // Unfiltered markers describe occupied intervals, not individual timestamps.
    private bool IsMarker(JobExecutionState state) => !Filtered &&
        state is JobExecutionState.Running or JobExecutionState.Queued or JobExecutionState.Cancelled;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _lifetime.RetireAsync(() => ValueTask.CompletedTask);

    private sealed record Lane(JobExecutionState State, long Total, long Peak, int Height);
}
