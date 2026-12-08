namespace Monica.JobScheduler.UI.UIJobScheduler.Support;

/// <summary>Determines the first responsive track size at which a pulse clock label has room.</summary>
internal static class SchedulerPulseAxis
{
    private static readonly int[] TRACK_WIDTHS = [240, 360, 480, 640, 960, 1200];

    internal static int? MinimumLabelTrackWidth(double tickPercent, double nowPercent)
    {
        if (tickPercent <= 3 || tickPercent >= 97) return null;

        // The Now pill sits before the capture line; reserve its footprint plus a clock-label clearance.
        foreach (var width in TRACK_WIDTHS)
        {
            var tick = tickPercent / 100 * width;
            var now = nowPercent / 100 * width;
            if (tick > 22 && tick < width - 22 && (tick < now - 134 - 22 || tick > now + 22))
                return width;
        }

        return null;
    }
}
