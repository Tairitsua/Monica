using System.Globalization;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Five contiguous retained records projected onto one clock or elapsed-duration scale.</summary>
internal sealed class JobTrajectoryWindow
{
    internal const int LENGTH = 5;
    private readonly DateTimeOffset _observed;
    private readonly double _scale;

    internal JobTrajectoryWindow(JobExecutionSummary[] records, int selected, DateTimeOffset observed,
        DateTimeOffset? next, TimeSpan? median, bool? preferClock)
    {
        _observed = observed;
        Start = Math.Clamp(selected - LENGTH / 2, 0, Math.Max(0, records.Length - LENGTH));
        Rows = records.Skip(Start).Take(LENGTH).ToArray();
        From = Rows.Min(Anchor);
        var last = Rows.Max(End);
        HasCapture = Start + Rows.Length == records.Length && observed >= last && observed - last <= last - From;
        HasCursor = HasCapture && next > observed && next - observed <= observed - From;
        To = HasCursor ? next!.Value : HasCapture ? observed : last;
        var span = Math.Max(1, (To - From).TotalMilliseconds);
        var durations = Rows.Select(Duration).OfType<TimeSpan>().ToArray();
        Comparable = durations.Length > 0;
        var peak = Math.Max(1, Math.Max(median?.TotalMilliseconds ?? 0, durations.Select(value => value.TotalMilliseconds).DefaultIfEmpty().Max()));
        Clock = !Comparable || (preferClock ?? (Rows.Length > 1 && peak / span >= .025));
        _scale = Clock ? span : peak;
    }

    internal int Start { get; }
    internal JobExecutionSummary[] Rows { get; }
    internal DateTimeOffset From { get; }
    internal DateTimeOffset To { get; }
    internal bool HasCapture { get; }
    internal bool HasCursor { get; }
    internal bool Comparable { get; }
    internal bool Clock { get; }
    internal TimeSpan Peak => TimeSpan.FromMilliseconds(_scale);

    internal static DateTimeOffset Anchor(JobExecutionSummary record) => record.RecurringOccurrenceUtc ?? record.CreatedAtUtc;
    private DateTimeOffset End(JobExecutionSummary record) => record.CompletedAtUtc ?? _observed;
    internal TimeSpan? Duration(JobExecutionSummary record) => record.State == JobExecutionState.Skipped
        ? null : SchedulerTimePresentation.GetExecutionDuration(record, _observed);
    internal double X(DateTimeOffset at) => X(at - From);
    internal double X(TimeSpan duration) => Math.Clamp(duration.TotalMilliseconds / _scale * 100, 0, 100);

    internal static string Percent(double value) => value.ToString("0.####", CultureInfo.InvariantCulture) + "%";
    internal static string Band(double start, double end) => $"left:{Percent(start)};width:{Percent(Math.Max(0, end - start))}";

    // Coincidence in the retained sample cannot identify which execution prevented admission.
    internal int OverlapCount(JobExecutionSummary selected, JobExecutionSummary[] records) =>
        selected.State == JobExecutionState.Skipped
            ? records.Count(row => IsActiveAt(row, Anchor(selected)))
            : records.Count(row => row.State == JobExecutionState.Skipped && IsActiveAt(selected, Anchor(row)));

    private bool IsActiveAt(JobExecutionSummary row, DateTimeOffset instant) =>
        Duration(row) is not null && row.StartedAtUtc <= instant && instant < End(row);
}
