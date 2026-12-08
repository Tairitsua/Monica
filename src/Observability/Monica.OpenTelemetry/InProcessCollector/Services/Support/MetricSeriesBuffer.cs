using System.Collections.ObjectModel;
using Monica.OpenTelemetry.InProcessCollector.Models;

namespace Monica.OpenTelemetry.InProcessCollector.Services.Support;

/// <summary>
/// Bounded ring buffer for one metric series identified by a stable tag set.
/// </summary>
internal sealed class MetricSeriesBuffer(
    string key,
    IReadOnlyDictionary<string, string> tags,
    int capacity,
    MetricSeriesAggregationMode aggregationMode)
{
    private readonly MetricPointSnapshot[] _samples = new MetricPointSnapshot[Math.Max(1, capacity)];
    private readonly object _gate = new();
    private int _count;
    private int _nextIndex;
    private double _runningValue;

    public string Key { get; } = key;

    private IReadOnlyDictionary<string, string> Tags { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(tags, StringComparer.Ordinal));

    public void Add(DateTimeOffset timestampUtc, double value)
    {
        lock (_gate)
        {
            _samples[_nextIndex] = new MetricPointSnapshot(timestampUtc, GetStoredValue(value));
            _nextIndex = (_nextIndex + 1) % _samples.Length;
            _count = Math.Min(_count + 1, _samples.Length);
        }
    }

    public TagSetSamples Snapshot(bool includeHistory)
    {
        int count;
        double current;
        double delta;
        DateTimeOffset lastUpdated;
        IReadOnlyList<MetricPointSnapshot> samples;

        lock (_gate)
        {
            count = _count;
            var latestIndex = _nextIndex == 0 ? _samples.Length - 1 : _nextIndex - 1;
            var previousIndex = latestIndex == 0 ? _samples.Length - 1 : latestIndex - 1;
            current = count > 0 ? _samples[latestIndex].Value : 0;
            delta = count > 1 ? current - _samples[previousIndex].Value : 0;
            lastUpdated = count > 0 ? _samples[latestIndex].TimestampUtc : DateTimeOffset.MinValue;
            samples = includeHistory ? CopySamples() : [];
        }

        return new TagSetSamples
        {
            Key = Key,
            Tags = Tags,
            CurrentValue = current,
            Delta = delta,
            LastUpdatedUtc = lastUpdated,
            RetainedSampleCount = count,
            Samples = samples,
            Histogram = includeHistory && aggregationMode == MetricSeriesAggregationMode.Histogram
                ? HistogramAggregator.Build(samples)
                : null
        };
    }

    private double GetStoredValue(double measurement)
    {
        if (aggregationMode != MetricSeriesAggregationMode.CumulativeDelta)
        {
            return measurement;
        }

        _runningValue += measurement;
        return _runningValue;
    }

    private IReadOnlyList<MetricPointSnapshot> CopySamples()
    {
        var ordered = new MetricPointSnapshot[_count];
        var start = _count == _samples.Length ? _nextIndex : 0;

        for (var i = 0; i < _count; i++)
        {
            ordered[i] = _samples[(start + i) % _samples.Length];
        }

        return Array.AsReadOnly(ordered);
    }
}

/// <summary>
/// Defines how raw <see cref="System.Diagnostics.Metrics.MeterListener"/> measurements become retained series values.
/// </summary>
internal enum MetricSeriesAggregationMode
{
    /// <summary>
    /// Retains each measurement as-is. Used by gauges, observable instruments, and histograms.
    /// </summary>
    LatestMeasurement,

    /// <summary>
    /// Treats each non-observable counter measurement as a delta and stores the running value.
    /// </summary>
    CumulativeDelta,

    /// <summary>
    /// Retains raw recorded values and builds approximate histogram statistics from the retained sample window.
    /// </summary>
    Histogram
}
