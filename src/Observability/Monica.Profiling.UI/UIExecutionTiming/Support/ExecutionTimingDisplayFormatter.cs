using Monica.Core.Diagnostics;
using System.Globalization;
using Monica.Profiling.ExecutionTiming.Models;

namespace Monica.Profiling.UI.UIExecutionTiming.Support;

internal static class ExecutionTimingDisplayFormatter
{

    public static string FormatMachineDateTime(DateTimeOffset? timestamp) =>
        timestamp?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;

    public static string FormatDuration(double milliseconds)
    {
        return $"{milliseconds:0.##}ms";
    }

    public static string FormatMemory(long? bytes)
    {
        return bytes.HasValue ? DiagnosticFormatter.FormatByteSize(bytes.Value) : "—";
    }

    public static string FormatRatePerMinute(ExecutionTimingStatistics statistics, DateTimeOffset asOf)
    {
        var elapsedMinutes = Math.Max((asOf - statistics.FirstRecordedAt).TotalMinutes, 1d);
        return $"{statistics.ExecutionCount / elapsedMinutes:0.##}";
    }

    public static string FormatRunningDuration(RunningExecutionTimingInfo operation, DateTimeOffset asOf)
    {
        return $"{Math.Max((asOf - operation.StartedAt).TotalSeconds, 0d):0.##}s";
    }
}
