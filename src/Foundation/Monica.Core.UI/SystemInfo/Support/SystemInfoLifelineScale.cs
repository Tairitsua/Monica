using System.Globalization;
using Monica.Core.UI.SystemInfo.Models;
using Monica.UI.Shared.Services;

namespace Monica.Core.UI.SystemInfo.Support;

/// <summary>Maps the two independent lifeline scales to the same percentages used by pins, ticks and inspection.</summary>
internal readonly record struct SystemInfoLifelineScale(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset? Capture = null)
{
    internal static SystemInfoLifelineScale Boot(SystemInfoSnapshot snapshot, SystemInfoApplicationStartup startup)
    {
        var process = snapshot.Process.StartedAtUtc;
        var first = snapshot.Artifact.ArtifactTimestampUtc is { } file && file < process && file > process.AddSeconds(-30)
            ? file : process;
        return new(first.AddMilliseconds(-900), startup.ReadyAtUtc.AddMilliseconds(1400));
    }

    // Reserve room for a short unobserved span without misreporting the instant under the cursor.
    internal double CapturePosition => Capture is not { } at || at >= End ? 100 :
        at <= Start ? 0 : Math.Clamp(100 * ((at - Start) / (End - Start)), 12, 92);

    internal double Position(DateTimeOffset at)
    {
        if (at <= Start) return 0;
        if (at >= End) return 100;
        if (Capture is { } split && split > Start && split < End)
        {
            var edge = CapturePosition;
            return at <= split
                ? edge * ((at - Start) / (split - Start))
                : edge + (100 - edge) * ((at - split) / (End - split));
        }

        return 100 * ((at - Start) / (End - Start));
    }

    internal DateTimeOffset Instant(double percent)
    {
        if (Capture is { } split && split > Start && split < End)
        {
            var edge = CapturePosition;
            return percent <= edge
                ? Start + (split - Start) * (percent / edge)
                : split + (End - split) * ((percent - edge) / (100 - edge));
        }

        return Start + (End - Start) * (percent / 100);
    }

    internal IEnumerable<(double Position, string Label)> BootTicks(DateTimeOffset process)
    {
        var duration = (End - process).TotalSeconds;
        var step = Math.Max(5, Math.Ceiling(duration / 25) * 5);
        for (var seconds = 0d; seconds <= duration; seconds += step)
        {
            var x = Position(process.AddSeconds(seconds));
            if (x is > 6 and < 95) yield return (x, $"+{seconds:0}s");
        }
    }

    internal IEnumerable<(double Position, string Label)> ClockTicks(MoTimeFormatter time)
    {
        var duration = End - Start;
        var spacing = duration.TotalMinutes / 5;
        var minutes = TickMinutes.FirstOrDefault(step => step >= spacing, (int)Math.Ceiling(spacing));
        var stepTicks = TimeSpan.FromMinutes(minutes).Ticks;
        var offset = time.ToDisplayTime(Start).Ticks % stepTicks;
        var previous = -10d;
        for (var at = Start.AddTicks(stepTicks - offset); at < End; at = at.AddTicks(stepTicks))
        {
            var x = Position(at);
            var multiDay = duration.TotalDays >= 1;
            if (x < (multiDay ? 10 : 6) || x > (multiDay ? 72 : 80) || x - previous < (multiDay ? 20 : 12)) continue;
            previous = x;
            yield return (x, time.Format(at, multiDay ? "MM-dd HH:mm" : "HH:mm"));
        }
    }

    private static readonly int[] TickMinutes = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440, 2880, 10080, 20160];
    internal static string Percent(double position) => position.ToString("0.###", CultureInfo.InvariantCulture) + "%";
}
