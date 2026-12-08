using System.Globalization;
using Monica.UI.Shared.Services;

namespace Monica.DevOps.UI.Git.Support;

internal static class GitActivityTime
{
    internal static DateTimeOffset FloorHour(DateTimeOffset instant, MoTimeFormatter clock)
    {
        var local = clock.ToDisplayTime(instant);
        return new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset).ToUniversalTime();
    }

    internal static string BucketKey(DateTimeOffset instant, MoTimeFormatter clock) =>
        FloorHour(instant, clock).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    internal static string Percent(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture) + "%";

    internal static string HoursLabel(DateTimeOffset start, MoTimeFormatter clock) =>
        clock.Format(start, "HH:mm") + "–" + clock.Format(start.AddHours(1), "HH:mm");

    internal static string TimeZoneId(TimeZoneInfo zone) =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
}
