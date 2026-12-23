using Microsoft.Extensions.Localization;
using Monica.JobScheduler.UI.Localization;
using System.Globalization;

namespace Monica.JobScheduler.UI.Support;

/// <summary>
/// Formats captured runtime values and classifies owner observations against their actual capture.
/// </summary>
internal static class SchedulerRuntimePresentation
{
    /// <summary>
    /// Formats one interval with the largest natural unit from days down to milliseconds.
    /// </summary>
    internal static string FormatInterval(TimeSpan value, IStringLocalizer<JobSchedulerResource> localizer)
    {
        if (value >= TimeSpan.FromDays(1))
        {
            return Format(localizer["Runtime:Format:Days"], value.TotalDays);
        }

        if (value >= TimeSpan.FromHours(1))
        {
            return Format(localizer["Runtime:Format:Hours"], value.TotalHours);
        }

        if (value >= TimeSpan.FromMinutes(1))
        {
            return Format(localizer["Runtime:Format:Minutes"], value.TotalMinutes);
        }

        if (value >= TimeSpan.FromSeconds(1))
        {
            return Format(localizer["Runtime:Format:Seconds"], value.TotalSeconds);
        }

        return Format(localizer["Runtime:Format:Milliseconds"], value.TotalMilliseconds);
    }

    /// <summary>
    /// Preserves every tick of an interval in invariant constant format for on-demand inspection.
    /// </summary>
    internal static string FormatExactInterval(TimeSpan value) => value.ToString("c", CultureInfo.InvariantCulture);

    private static string Format(string pattern, double value) =>
        string.Format(pattern, value.ToString("0.##", CultureInfo.CurrentCulture));
}
