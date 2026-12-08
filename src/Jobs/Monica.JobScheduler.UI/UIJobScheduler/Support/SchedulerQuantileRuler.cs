using Monica.JobScheduler.Models.Analytics;

namespace Monica.JobScheduler.UI.UIJobScheduler.Support;

/// <summary>Places measured duration percentiles on a logarithmic ruler without inventing missing measurements.</summary>
internal static class SchedulerQuantileRuler
{
    private const double MIN_LABEL_GAP = 12;

    /// <summary>
    /// Position is a percentage of the logarithmic interval. Lane 0 is below the track, lane 1 above,
    /// with subsequent pairs providing additional vertical tiers for clustered percentiles.
    /// </summary>
    internal readonly record struct Pin(int Percentile, double Position, int Lane);

    internal static IReadOnlyList<Pin> Place(JobExecutionDurationStatistics duration)
    {
        if (duration.Count == 0 || duration.Minimum is not { } minimum || duration.Maximum is not { } maximum)
            return [];

        var logMin = Math.Log(1 + Math.Max(0, minimum.TotalMilliseconds));
        var logMax = Math.Log(1 + Math.Max(0, maximum.TotalMilliseconds));
        (int Percentile, TimeSpan? Value)[] quantiles =
        [
            (50, duration.P50), (90, duration.P90), (95, duration.P95), (99, duration.P99)
        ];
        var pins = new List<Pin>(quantiles.Length);
        foreach (var (percentile, value) in quantiles)
        {
            if (value is null) continue;
            var position = logMax <= logMin ? 50
                : Math.Clamp((Math.Log(1 + Math.Max(0, value.Value.TotalMilliseconds)) - logMin) / (logMax - logMin) * 100, 0, 100);
            // Adjacent labels alternate sides first. A third or fourth near-identical value gets
            // another tier on that side, rather than obscuring an existing label.
            var lane = pins.Count > 0 && Math.Abs(position - pins[^1].Position) < MIN_LABEL_GAP
                ? 1 - pins[^1].Lane % 2
                : 0;
            while (pins.Any(pin => pin.Lane == lane && Math.Abs(position - pin.Position) < MIN_LABEL_GAP))
                lane += 2;
            pins.Add(new(percentile, position, lane));
        }

        return pins;
    }
}
