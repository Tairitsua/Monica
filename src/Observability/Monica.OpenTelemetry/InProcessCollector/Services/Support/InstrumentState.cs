using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.Modules;

namespace Monica.OpenTelemetry.InProcessCollector.Services.Support;

/// <summary>
/// Retains bounded series data for one published metric instrument.
/// </summary>
internal sealed class InstrumentState(Instrument instrument, ModuleOpenTelemetryOption option)
{
    private readonly ConcurrentDictionary<string, MetricSeriesBuffer> _series = new(StringComparer.Ordinal);
    private readonly object _seriesGate = new();
    private long _droppedSamples;

    public Instrument Instrument { get; } = instrument;

    public string InstrumentId { get; } = Guid.NewGuid().ToString("N");

    public string Kind { get; } = InstrumentKindResolver.Resolve(instrument);

    private MetricSeriesAggregationMode AggregationMode { get; } = ResolveAggregationMode(instrument);

    public void Record(double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var normalizedTags = NormalizeTags(tags);
        var key = BuildTagSetKey(normalizedTags);

        if (!_series.TryGetValue(key, out var buffer))
        {
            lock (_seriesGate)
            {
                if (!_series.TryGetValue(key, out buffer))
                {
                    if (_series.Count >= option.MaxTagSetsPerInstrument)
                    {
                        Interlocked.Increment(ref _droppedSamples);
                        return;
                    }

                    buffer = new MetricSeriesBuffer(
                        key,
                        normalizedTags,
                        option.SamplesPerSeries,
                        AggregationMode);
                    _series[key] = buffer;
                }
            }
        }

        buffer.Add(DateTimeOffset.UtcNow, value);
    }

    private static MetricSeriesAggregationMode ResolveAggregationMode(Instrument instrument)
    {
        if (instrument.IsObservable)
        {
            return MetricSeriesAggregationMode.LatestMeasurement;
        }

        return InstrumentKindResolver.Resolve(instrument) switch
        {
            "Counter" or "UpDownCounter" => MetricSeriesAggregationMode.CumulativeDelta,
            "Histogram" => MetricSeriesAggregationMode.Histogram,
            _ => MetricSeriesAggregationMode.LatestMeasurement
        };
    }

    public InstrumentSnapshot Snapshot(bool includeAllHistory, string? selectedSeriesKey)
    {
        var tagSets = _series.Values
            .Select(series => series.Snapshot(includeAllHistory || series.Key == selectedSeriesKey))
            .OrderBy(static series => series.Key, StringComparer.Ordinal)
            .ToArray();

        var droppedSamples = Interlocked.Read(ref _droppedSamples);
        return new InstrumentSnapshot
        {
            InstrumentId = InstrumentId,
            MeterName = Instrument.Meter.Name,
            MeterVersion = Instrument.Meter.Version,
            Name = Instrument.Name,
            Kind = Kind,
            Unit = Instrument.Unit,
            Description = Instrument.Description,
            IsObservable = Instrument.IsObservable,
            Overflow = droppedSamples > 0,
            DroppedSamples = droppedSamples,
            TagSets = Array.AsReadOnly(tagSets)
        };
    }

    private static IReadOnlyDictionary<string, string> NormalizeTags(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (tags.Length == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var normalized = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            normalized[tag.Key] = Convert.ToString(tag.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return new Dictionary<string, string>(normalized, StringComparer.Ordinal);
    }

    private static string BuildTagSetKey(IReadOnlyDictionary<string, string> tags)
    {
        if (tags.Count == 0)
        {
            return string.Empty;
        }

        var key = new StringBuilder();
        foreach (var tag in tags)
        {
            // Length prefixes preserve control separators, empty strings and arbitrary UTF-16 data.
            key.Append(tag.Key.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(tag.Key);
            key.Append(tag.Value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(tag.Value);
        }
        return key.ToString();
    }
}
