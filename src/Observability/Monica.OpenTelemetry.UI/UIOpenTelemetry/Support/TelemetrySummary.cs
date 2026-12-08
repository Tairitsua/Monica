using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

internal sealed record TelemetryTagCardinality(string Key, int DistinctCount, string? Pattern);

internal sealed class TelemetryInstrumentSummary(InstrumentSnapshot instrument, int cap)
{
    public InstrumentSnapshot Instrument { get; } = instrument;
    public bool HasNonFinite { get; } = instrument.TagSets.Any(series =>
        !double.IsFinite(series.CurrentValue) || !double.IsFinite(series.Delta));
    public IReadOnlyList<TelemetryTagCardinality> TagKeys => field ??= GetTagKeys(Instrument.TagSets);
    public int SeriesCount => Instrument.TagSets.Count;
    public bool Unmeasured => SeriesCount == 0;
    public bool NearCap => !Instrument.Overflow && cap > 0 && Saturation >= 0.8;
    public bool NeedsAttention => Instrument.Overflow || HasNonFinite;
    public double Saturation => cap <= 0 ? 0 : (double)SeriesCount / cap;
    public bool InLadderTail => !NeedsAttention && !NearCap && Saturation < 0.1;
    public long RetainedSamples => Instrument.TagSets.Sum(series => (long)series.RetainedSampleCount);
    public DateTimeOffset? Latest => Instrument.TagSets.Max(series => (DateTimeOffset?)series.LastUpdatedUtc);

    public string Family => Instrument.Kind switch
    {
        "Histogram" => "histogram",
        "Counter" or "UpDownCounter" or "ObservableCounter" or "ObservableUpDownCounter" => "counter",
        _ => "gauge"
    };

    public MoVisualRole KindRole => Family switch
    {
        "histogram" => MoVisualRole.Primary,
        "counter" => MoVisualRole.Info,
        _ => MoVisualRole.Third
    };

    public MoVisualRole MeterRole => Instrument.MeterName.StartsWith("Monica.", StringComparison.Ordinal)
        ? MoVisualRole.Primary
        : Instrument.MeterName.StartsWith("System.", StringComparison.Ordinal) ||
          Instrument.MeterName.StartsWith("Microsoft.", StringComparison.Ordinal) ||
          Instrument.MeterName.StartsWith("OpenTelemetry.", StringComparison.Ordinal)
            ? MoVisualRole.Third
            : MoVisualRole.Neutral;

    public int Severity => Instrument.Overflow ? 0 : HasNonFinite ? 1 : NearCap ? 2 : Unmeasured ? 4 : 3;
    public MoVisualRole IntegrityRole => Severity switch
    {
        0 or 2 => MoVisualRole.Warning,
        1 => MoVisualRole.Error,
        4 => MoVisualRole.Neutral,
        _ => MoVisualRole.Success
    };
    public MoVisualRole BarRole => Severity == 3 ? KindRole : IntegrityRole;

    public bool IncludesStatus(string? status) => status switch
    {
        "attention" => NeedsAttention,
        "overflow" => Instrument.Overflow,
        "nonFinite" => HasNonFinite,
        "nearCap" => NearCap,
        "unmeasured" => Unmeasured,
        _ => true
    };

    public bool Matches(string? text) => string.IsNullOrWhiteSpace(text) ||
        Instrument.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        Instrument.MeterName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        Instrument.Unit?.Contains(text, StringComparison.OrdinalIgnoreCase) == true ||
        Instrument.Description?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;

    public static TagSetSamples? DefaultSeries(InstrumentSnapshot instrument) =>
        instrument.TagSets.FirstOrDefault(series => !double.IsFinite(series.CurrentValue)) ??
        instrument.TagSets.OrderByDescending(series => series.RetainedSampleCount)
            .ThenByDescending(series => series.LastUpdatedUtc).FirstOrDefault();

    internal static IReadOnlyList<TelemetryTagCardinality> GetTagKeys(IReadOnlyList<TagSetSamples> series) =>
        series.SelectMany(row => row.Tags)
            .GroupBy(tag => tag.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var values = group.Select(tag => tag.Value).Distinct(StringComparer.Ordinal).ToArray();
                return new TelemetryTagCardinality(group.Key, values.Length, DominantPattern(values));
            })
            .OrderByDescending(tag => tag.DistinctCount)
            .ThenBy(tag => tag.Key, StringComparer.Ordinal)
            .ToArray();

    private static string? DominantPattern(string[] values)
    {
        if (values.Length < 6) return null;

        var pattern = values.Select(value =>
            {
                var delimiter = value.Length < 2 ? -1 : value.LastIndexOfAny(['-', '_', '.', '/'], value.Length - 2);
                return delimiter < 0 ? null : value[..(delimiter + 1)];
            })
            .Where(value => value is not null)
            .GroupBy(value => value!, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => group.Key.Length)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        return pattern is not null && pattern.Count() >= Math.Max(4, (int)(values.Length * 0.45))
            ? pattern.Key + "*" : null;
    }
}
