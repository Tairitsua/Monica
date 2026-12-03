using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.Pages;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.State;

namespace Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

internal static class TelemetryRoute
{
    public const string OVERVIEW = UIOpenTelemetryDashboardPage.PAGE_URL;
    public const string SERIES = UIOpenTelemetryDashboardPage.SERIES_URL;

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

    public static string OverviewReturn(string? back) =>
        back is not null && (back.Equals(OVERVIEW, StringComparison.Ordinal) ||
            back.StartsWith(OVERVIEW + "?", StringComparison.Ordinal)) ? back : OVERVIEW;

    public static string SampleToken(MetricPointSnapshot point) =>
        FormattableString.Invariant($"{point.TimestampUtc.UtcTicks}:{BitConverter.DoubleToUInt64Bits(point.Value):X16}");

    public static int PositivePage(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page > 0 ? page : 1;
}
