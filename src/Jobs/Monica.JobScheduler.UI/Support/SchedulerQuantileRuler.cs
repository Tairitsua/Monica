using Monica.JobScheduler.Models.Analytics;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Projects percentiles and per-job maxima onto one measured duration scale.</summary>
internal readonly record struct SchedulerQuantileRuler(TimeSpan Minimum, TimeSpan Maximum)
{
    internal bool Logarithmic => Minimum > TimeSpan.Zero && Maximum / Minimum >= 10;

    internal static SchedulerQuantileRuler? Create(JobExecutionDurationStatistics duration) =>
        duration is { Count: > 0, Minimum: { } minimum, Maximum: { } maximum } ? new(minimum, maximum) : null;

    /// <summary>Returns the position in percent with an inset for endpoint markers.</summary>
    internal double Position(TimeSpan value)
    {
        if (Maximum == Minimum) return 50;
        var fraction = Logarithmic
            ? Math.Log(value / Minimum) / Math.Log(Maximum / Minimum)
            : (value - Minimum) / (Maximum - Minimum);
        return 2 + 96 * fraction;
    }
}
