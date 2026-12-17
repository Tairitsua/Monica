using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.Pages;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.State;

namespace Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

internal static class TelemetryRoute
{
    // Links resolve against the host's base element, including its optional PathBase.
    public static readonly string OVERVIEW = UIOpenTelemetryDashboardPage.PAGE_URL.TrimStart('/');
    public static readonly string SERIES = UIOpenTelemetryDashboardPage.SERIES_URL.TrimStart('/');

    public static Dictionary<string, string?> Read(Uri uri) =>
        QueryHelpers.ParseQuery(uri.Query).ToDictionary(pair => pair.Key, pair => pair.Value.Count == 1 ? pair.Value[0] : null,
            StringComparer.OrdinalIgnoreCase);

    public static string Update(Uri uri, params (string Key, string? Value)[] changes)
    {
        var query = Read(uri);
        foreach (var (key, value) in changes)
        {
            if (value is null) query.Remove(key);
            else query[key] = value;
        }
        return QueryHelpers.AddQueryString(uri.AbsolutePath, query) + uri.Fragment;
    }

    public static string Inspect(InstrumentSnapshot instrument, TagSetSamples? series, string? back = null) =>
        QueryHelpers.AddQueryString(SERIES, new Dictionary<string, string?>
        {
            ["instrument"] = instrument.InstrumentId,
            ["series"] = series is null ? null : OpenTelemetryJsonSummaryExporter.EncodeUtf16(series.Key),
            ["return"] = back
        });

    public static string OverviewReturn(string? back, string overviewPath) =>
        back is not null && (back.Equals(overviewPath, StringComparison.Ordinal) ||
            back.StartsWith(overviewPath + "?", StringComparison.Ordinal)) ? back : overviewPath;

    public static string SampleToken(MetricPointSnapshot point) =>
        FormattableString.Invariant($"{point.TimestampUtc.UtcTicks}:{BitConverter.DoubleToUInt64Bits(point.Value):X16}");

    public static int PositivePage(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : 1;
}
