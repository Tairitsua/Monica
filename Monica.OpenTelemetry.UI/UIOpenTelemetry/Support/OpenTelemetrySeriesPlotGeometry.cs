using Monica.OpenTelemetry.InProcessCollector.Models;

namespace Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

internal sealed record OpenTelemetrySeriesPlotPoint(
    MetricPointSnapshot Sample, int SourceIndex, DateTimeOffset TimestampUtc, double RawValue, double X, double Y);
internal sealed record OpenTelemetrySeriesPlotTick(double Value, double Y);
internal sealed record OpenTelemetrySeriesTimeTick(DateTimeOffset TimestampUtc, double X);

/// <summary>
/// Projects every finite raw observation using its actual UTC timestamp. Non-finite observations
/// retain their time-domain extent and break line segments; no units or counter rates are inferred.
/// </summary>
internal sealed class OpenTelemetrySeriesPlotGeometry
{
    public const double Width = 1000;
    public const double Height = 240;
    public const double Left = 24;
    public const double Right = Width - Left;
    public const double Top = 12;
    public const double Bottom = Height - Top;

    private OpenTelemetrySeriesPlotGeometry() { }

    public bool IsMissingInput { get; private init; }
    public int InputCount { get; private init; }
    public int OmittedValueCount { get; private init; }
    public bool HasValues => Points.Count > 0;
    public double Minimum { get; private init; }
    public double Maximum { get; private init; }
    public DateTimeOffset? StartTimeUtc { get; private init; }
    public DateTimeOffset? EndTimeUtc { get; private init; }
    public IReadOnlyList<OpenTelemetrySeriesPlotPoint> Points { get; private init; } = [];
    public IReadOnlyList<OpenTelemetrySeriesPlotPoint> Anomalies { get; private init; } = [];
    public IReadOnlyList<IReadOnlyList<OpenTelemetrySeriesPlotPoint>> Segments { get; private init; } = [];
    public IReadOnlyList<OpenTelemetrySeriesPlotTick> ValueTicks { get; private init; } = [];
    public IReadOnlyList<OpenTelemetrySeriesTimeTick> TimeTicks { get; private init; } = [];

    public static OpenTelemetrySeriesPlotGeometry Create(IReadOnlyList<MetricPointSnapshot>? samples,
        bool increments = false, bool niceAxis = false)
    {
        if (samples is null || samples.Count == 0) return new() { IsMissingInput = samples is null };
        var readings = samples.Select((sample, index) => new Reading(sample, index, sample.TimestampUtc.ToUniversalTime(),
                !increments ? sample.Value : index == 0 ? double.NaN : sample.Value - samples[index - 1].Value))
            .OrderBy(static reading => reading.TimestampUtc).ThenBy(static reading => reading.SourceIndex).ToArray();
        var start = readings[0].TimestampUtc;
        var end = readings[^1].TimestampUtc;
        var spanTicks = end.Ticks - start.Ticks;
        double X(DateTimeOffset timestamp) => spanTicks == 0 ? (Left + Right) / 2 :
            Left + (double)(timestamp.Ticks - start.Ticks) / spanTicks * (Right - Left);
        var anomalies = readings.Where(reading => !double.IsFinite(reading.Sample.Value)).Select(reading =>
            new OpenTelemetrySeriesPlotPoint(reading.Sample, reading.SourceIndex, reading.TimestampUtc,
                reading.Sample.Value, X(reading.TimestampUtc), Top)).ToArray();
        var times = spanTicks == 0
            ? new[] { new OpenTelemetrySeriesTimeTick(start, X(start)) }
            : new[] { start, start.AddTicks(spanTicks / 2), end }
                .Select(timestamp => new OpenTelemetrySeriesTimeTick(timestamp, X(timestamp))).ToArray();
        var valid = readings.Where(static reading => double.IsFinite(reading.PlotValue)).ToArray();
        if (valid.Length == 0) return new()
        {
            InputCount = samples.Count, OmittedValueCount = samples.Count, StartTimeUtc = start, EndTimeUtc = end,
            TimeTicks = times, Anomalies = anomalies
        };

        var minimum = Math.Min(0, valid.Min(static reading => reading.PlotValue));
        var maximum = Math.Max(0, valid.Max(static reading => reading.PlotValue));
        if (minimum == maximum) maximum = 1;
        var intervals = 4;
        if (niceAxis && TickRange(minimum, maximum) is { } range)
            (minimum, maximum, intervals) = range;

        var points = new List<OpenTelemetrySeriesPlotPoint>(valid.Length);
        var segments = new List<IReadOnlyList<OpenTelemetrySeriesPlotPoint>>();
        var segment = new List<OpenTelemetrySeriesPlotPoint>();
        foreach (var reading in readings)
        {
            if (!double.IsFinite(reading.PlotValue))
            {
                if (segment.Count > 0) segments.Add(Array.AsReadOnly(segment.ToArray()));
                segment.Clear();
                continue;
            }
            var point = new OpenTelemetrySeriesPlotPoint(reading.Sample, reading.SourceIndex,
                reading.TimestampUtc, reading.Sample.Value, X(reading.TimestampUtc), ProjectY(reading.PlotValue, minimum, maximum));
            points.Add(point);
            segment.Add(point);
        }
        if (segment.Count > 0) segments.Add(Array.AsReadOnly(segment.ToArray()));
        var ticks = Enumerable.Range(0, intervals + 1).Select(index =>
        {
            var fraction = index / (double)intervals;
            // Convex interpolation and a normalized axis avoid overflow for opposite signed binary64 extremes.
            return new OpenTelemetrySeriesPlotTick(maximum * (1 - fraction) + minimum * fraction,
                Top + fraction * (Bottom - Top));
        }).ToArray();
        return new()
        {
            InputCount = samples.Count,
            OmittedValueCount = samples.Count - valid.Length,
            Minimum = minimum,
            Maximum = maximum,
            StartTimeUtc = start,
            EndTimeUtc = end,
            Points = Array.AsReadOnly(points.ToArray()),
            Anomalies = Array.AsReadOnly(anomalies),
            Segments = Array.AsReadOnly(segments.ToArray()),
            ValueTicks = Array.AsReadOnly(ticks),
            TimeTicks = Array.AsReadOnly(times)
        };
    }

    public double ValueY(double value) => ProjectY(value, Minimum, Maximum);

    private static (double Minimum, double Maximum, int Intervals)? TickRange(double minimum, double maximum)
    {
        var rough = (maximum - minimum) / 4;
        if (!double.IsFinite(rough) || rough <= 0) return null;
        var decade = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        if (decade == 0) return null;
        var normalized = rough / decade;
        var step = decade * (normalized switch { <= 1 => 1, <= 2 => 2, <= 2.5 => 2.5, <= 5 => 5, _ => 10 });
        var low = Math.Floor(minimum / step);
        var high = Math.Ceiling(maximum / step);
        var roundedMinimum = low * step;
        var roundedMaximum = high * step;
        if (!double.IsFinite(roundedMinimum) || !double.IsFinite(roundedMaximum) ||
            roundedMinimum > minimum || roundedMaximum < maximum || high - low is < 1 or > 8)
            return null;
        return (roundedMinimum, roundedMaximum, (int)(high - low));
    }

    private static double ProjectY(double value, double minimum, double maximum)
    {
        var span = maximum - minimum;
        if (double.IsFinite(span) && span > 0)
            return Bottom - ((value - minimum) / span) * (Bottom - Top);

        // A normalized range avoids overflow when signed binary64 endpoints approach their limits.
        var magnitude = Math.Max(Math.Abs(minimum), Math.Abs(maximum));
        var scaledMinimum = minimum / magnitude;
        var scaledMaximum = maximum / magnitude;
        return Bottom - (value / magnitude - scaledMinimum) / (scaledMaximum - scaledMinimum) * (Bottom - Top);
    }

    private sealed record Reading(MetricPointSnapshot Sample, int SourceIndex, DateTimeOffset TimestampUtc, double PlotValue);
}
