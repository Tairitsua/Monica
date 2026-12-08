using System.Globalization;
using Monica.OpenTelemetry.InProcessCollector.Models;

namespace Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

internal static class TelemetrySeriesData
{
    public static string Raw(double value) => double.IsPositiveInfinity(value) ? "+Infinity" :
        value.ToString("G17", CultureInfo.InvariantCulture);

    public static bool IsHistogram(InstrumentSnapshot instrument) => instrument.Kind == "Histogram";
    public static bool IsMonotonic(InstrumentSnapshot instrument) => instrument.Kind is "Counter" or "ObservableCounter";

    public static string Tags(TagSetSamples series) => string.Join(", ", series.Tags.Select(tag => $"{tag.Key}={tag.Value}"));

    public static int? BucketIndex(double value, IReadOnlyList<HistogramBucketSnapshot> buckets)
    {
        if (!double.IsFinite(value)) return null;
        for (var index = 0; index < buckets.Count; index++)
        {
            var bucket = buckets[index];
            if ((index == 0 ? value >= bucket.LowerBound : value > bucket.LowerBound) && value <= bucket.UpperBound)
                return index;
        }
        return null;
    }

    public static IReadOnlyList<HistogramBucketSnapshot> BuildLogBuckets(IReadOnlyList<MetricPointSnapshot> samples)
    {
        var values = samples.Select(sample => sample.Value).Where(double.IsFinite).Order().ToArray();
        if (values.Length < 2 || values[0] <= 0 || values[^1] / values[0] < 2) return [];

        var minimum = values[0];
        var maximum = values[^1];
        var edges = new SortedSet<double> { minimum, maximum };
        var minimumExponent = (int)Math.Floor(Math.Log10(minimum));
        var maximumExponent = (int)Math.Ceiling(Math.Log10(maximum));
        for (var exponent = minimumExponent; exponent <= maximumExponent; exponent++)
        {
            // Subnormal decades need a decimal parse to preserve representable 1-2-5 edges.
            foreach (var multiplier in new[] { 1, 2, 5 })
            {
                var edge = double.Parse(FormattableString.Invariant($"{multiplier}e{exponent}"), CultureInfo.InvariantCulture);
                if (edge > minimum && edge < maximum) edges.Add(edge);
            }
        }

        if (edges.Count < 3) return [];
        var bounds = edges.ToArray();
        var buckets = new HistogramBucketSnapshot[bounds.Length - 1];
        var cursor = 0;
        for (var index = 0; index < buckets.Length; index++)
        {
            var start = cursor;
            var upper = bounds[index + 1];
            while (cursor < values.Length && values[cursor] <= upper) cursor++;
            buckets[index] = new HistogramBucketSnapshot
            {
                LowerBound = bounds[index],
                UpperBound = upper,
                Count = cursor - start
            };
        }
        return buckets;
    }
}
