using System.Collections.Concurrent;
using System.Collections.ObjectModel;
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
        var (key, normalizedTags) = NormalizeTags(tags);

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

    private static (string Key, IReadOnlyDictionary<string, string> Tags) NormalizeTags(
        ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (tags.IsEmpty) return (string.Empty, ReadOnlyDictionary<string, string>.Empty);

        var normalized = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in tags)
            normalized[name] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

        var key = new StringBuilder();
        foreach (var (name, value) in normalized)
        {
            // Length prefixes preserve control separators, empty strings and arbitrary UTF-16 data.
            key.Append(name.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(name);
            key.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
        return (key.ToString(), normalized);
    }
}
