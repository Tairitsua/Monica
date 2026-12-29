using System.Globalization;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Profiling.UI.MemoryDiagnostics.Support;

/// <summary>
/// Formats memory evidence without conflating its measurement bases or changing recorded values.
/// </summary>
internal static class MemoryAnalysisDisplayFormatter
{
    private const string UNAVAILABLE = "—";
    private static readonly string[] BYTE_UNITS = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    /// <summary>
    /// Formats a byte count with explicit binary units.
    /// </summary>
    public static string Bytes(long value) => FormatBytes(value, signed: false);

    /// <summary>
    /// Formats signed byte movement. The caller supplies the sign according to the displayed subtraction order.
    /// This value is not an exact count of freed objects, and negative movement is not a failure.
    /// </summary>
    public static string SignedBytes(long value) => FormatBytes(value, signed: true);

    public static string CompactBytes(long value) => Compact(value);

    public static string CellSize(long scale) => Compact(scale / (decimal)HeapProjection.CELL_COUNT);

    private static string Compact(decimal value)
    {
        var (number, unit) = ByteParts(value, signed: false, compact: true);
        return $"{number} {unit}";
    }

    public static MoVisualRole GroupRole(string group) => group switch
    {
        "used" or "live" or "heap" => MoVisualRole.Primary,
        "large" or "occupied" => MoVisualRole.Info,
        "spare" => MoVisualRole.Third,
        "gaps" => MoVisualRole.Warning,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Formats a recorded integer count.</summary>
    public static string Count(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>Formats a recorded percentage without applying a severity threshold or a bound.</summary>
    public static string Percent(double value) => $"{value.ToString("0.0", CultureInfo.CurrentCulture)}%";

    /// <summary>
    /// Formats numerator divided by the reported denominator as a percentage. A nonpositive denominator
    /// is unavailable; a reported ratio is neither clamped to 100 percent nor treated as a health decision.
    /// </summary>
    public static string RatioPercent(long numerator, long denominator) =>
        denominator > 0 ? Percent((double)numerator / denominator * 100d) : UNAVAILABLE;

    /// <summary>Formats the exposed pause duration in milliseconds without calling it total collection time.</summary>
    public static string Milliseconds(TimeSpan value) =>
        $"{value.TotalMilliseconds.ToString("0.00", CultureInfo.CurrentCulture)} ms";

    /// <summary>Formats an unscaled integer as culture-independent exact evidence.</summary>
    public static string Raw(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Formats an unscaled floating-point measurement as culture-independent round-trip evidence.</summary>
    public static string Raw(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string TrackWidth(long part, long scale) => scale > 0
        ? Math.Clamp((double)part / scale, 0d, 1d).ToString("0.###%", CultureInfo.InvariantCulture)
        : "0%";

    public static (string Value, string Unit) ByteParts(long value) => ByteParts(value, signed: false);

    private static string FormatBytes(decimal value, bool signed)
    {
        var (number, unit) = ByteParts(value, signed);
        return $"{number} {unit}";
    }

    private static (string Value, string Unit) ByteParts(decimal value, bool signed, bool compact = false)
    {
        var unit = 0;
        while (Math.Abs(value) >= 1024m && unit < BYTE_UNITS.Length - 1)
        {
            value /= 1024m;
            unit++;
        }

        var format = signed ? "+0.##;-0.##;0" : compact ? "0.#" : "0.##";
        return (value.ToString(format, CultureInfo.CurrentCulture), BYTE_UNITS[unit]);
    }

}
