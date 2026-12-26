using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.Core.UI.Localization;
using Monica.Core.UI.SystemInfo.Models;
using Monica.UI.Icons;

namespace Monica.Core.UI.SystemInfo.Support;

internal sealed record SystemInfoEvent(string Key, string Name, DateTimeOffset At, string Icon);

internal static class SystemInfoTiming
{
    internal static List<SystemInfoEvent> Events(SystemInfoSnapshot snapshot, IStringLocalizer<SystemInfoResource> text)
    {
        var events = new List<SystemInfoEvent>(5)
        {
            new("process", text["Page:Time:Process"], snapshot.Process.StartedAtUtc, MoIcons.Play),
            new("sample", text["Page:Time:Sample"], snapshot.CapturedAtUtc, MoIcons.Camera)
        };
        if (snapshot.Artifact.ArtifactTimestampUtc is { } file)
            events.Add(new("file", text["Page:Time:Written"], file, MoIcons.Package));
        if (snapshot.Startup is { } startup)
        {
            events.Add(new("begin", text["Page:Time:Begin"], startup.StartedAtUtc, MoIcons.Timer));
            events.Add(new("ready", text["Page:Time:Ready"], startup.ReadyAtUtc, MoIcons.Check));
        }
        return events.OrderBy(e => e.At).ToList();
    }

    internal static string Days(int count, IStringLocalizer<SystemInfoResource> text) =>
        text[count == 1 ? "Page:Time:Day" : "Page:Time:Days", count];

    internal static string Duration(TimeSpan value, IStringLocalizer<SystemInfoResource> text)
    {
        var days = value.Days == 0 ? "" : $"{Days(value.Days, text)} ";
        return days + value.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    }

    internal static string Offset(TimeSpan delta, IStringLocalizer<SystemInfoResource> text)
    {
        if (delta == TimeSpan.Zero) return "0 ms";
        var sign = delta > TimeSpan.Zero ? "+" : "−";
        var span = delta.Duration();
        if (span.TotalMilliseconds < 1000) return $"{sign}{span.TotalMilliseconds:0.###} ms";
        if (span.TotalSeconds < 60) return $"{sign}{span.TotalSeconds:0.000} s";
        return sign + Duration(span, text);
    }
}
