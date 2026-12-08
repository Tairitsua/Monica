namespace Monica.AI.UI.UIChat.Support;

/// <summary>A single event or an explicitly grouped cluster occupying one of three timeline lanes.</summary>
internal sealed record TrajectoryTimelineMark(int Lane, double Start, double End, IReadOnlyList<TrajectoryRecord> Records)
{
    internal bool IsEvent => Lane == 0 || Records.All(record => record.Step?.CompletedAt is null && record.Step?.Status != AI.Chat.Models.ChatExecutionStatus.Running);
    internal TrajectoryRecord First => Records[0];
}

internal static class TrajectoryTimelineProjection
{
    private const int BUCKETS_PER_LANE = 160;

    internal static IReadOnlyList<TrajectoryTimelineMark> Create(ChatTrajectoryProjection projection,
        TrajectoryViewport viewport, DateTimeOffset now, bool sequence = false)
    {
        var origin = projection.Origin ?? now;
        // The sequence lens gives each record one slot. The duration lens uses observed time.
        var positions = sequence
            ? projection.Records.Select((record, index) => (Record: record, Start: (double)index, End: index + .86))
            : projection.Records.Where(record => record.StartedAt.HasValue).Select(record => (
                Record: record,
                Start: (record.StartedAt!.Value - origin).TotalSeconds,
                End: ((ChatTrajectoryProjection.End(record, now) ?? record.StartedAt!.Value) - origin).TotalSeconds));
        return positions
            .Where(item => item.Start <= viewport.End && item.End >= viewport.Start)
            .GroupBy(item => (item.Record.Lane, Bucket: (int)Math.Clamp(
                (item.Start - viewport.Start) / viewport.Width * BUCKETS_PER_LANE, 0, BUCKETS_PER_LANE - 1)))
            .Select(group => new TrajectoryTimelineMark(group.Key.Lane, group.Min(item => item.Start),
                group.Max(item => item.End), group.Select(item => item.Record).ToArray()))
            .OrderBy(mark => mark.Start).ToArray();
    }
}
