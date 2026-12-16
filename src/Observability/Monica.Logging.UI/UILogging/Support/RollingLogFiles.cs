using System.Globalization;
using Monica.Modules;
using Serilog;

namespace Monica.Logging.UI.UILogging.Support;

/// <summary>Identifies Serilog file generations by period and numeric sequence, independent of last-write times.</summary>
internal static class RollingLogFiles
{
    public static string ResolveLatest(string basePath, ModuleLoggingOption options)
    {
        var directory = Path.GetDirectoryName(basePath)!;
        if (!Directory.Exists(directory) || (!options.RollOnFileSizeLimit && options.RollingInterval == RollingInterval.Infinite))
            return basePath;

        var pattern = Path.GetFileNameWithoutExtension(basePath) + "*" + Path.GetExtension(basePath);
        var files = Directory.EnumerateFiles(directory, pattern, new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        });
        return SelectLatest(basePath, options, files);
    }

    public static string SelectLatest(string basePath, ModuleLoggingOption options, IEnumerable<string> files)
    {
        var prefix = Path.GetFileNameWithoutExtension(basePath);
        var extension = Path.GetExtension(basePath);
        var format = options.RollingInterval switch
        {
            RollingInterval.Infinite => "",
            RollingInterval.Year => "yyyy",
            RollingInterval.Month => "yyyyMM",
            RollingInterval.Day => "yyyyMMdd",
            RollingInterval.Hour => "yyyyMMddHH",
            RollingInterval.Minute => "yyyyMMddHHmm",
            _ => throw new ArgumentOutOfRangeException(nameof(options.RollingInterval))
        };
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var latest = basePath;
        (DateTime Period, int Sequence) highest = (default, -1);
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file.AsSpan());
            if (!name.StartsWith(prefix, comparison) || !Path.GetExtension(file.AsSpan()).Equals(extension, comparison))
                continue;

            var suffix = name[prefix.Length..];
            var period = default(DateTime);
            if (suffix.Length < format.Length || format.Length > 0 &&
                !DateTime.TryParseExact(suffix[..format.Length], format, CultureInfo.InvariantCulture, DateTimeStyles.None, out period))
                continue;

            var sequence = 0;
            var number = suffix[format.Length..];
            if (!number.IsEmpty && (!options.RollOnFileSizeLimit || number.Length < 4 || number[0] != '_' ||
                !int.TryParse(number[1..], NumberStyles.None, CultureInfo.InvariantCulture, out sequence)))
                continue;

            if (highest.CompareTo((period, sequence)) >= 0) continue;
            highest = (period, sequence);
            latest = file;
        }
        return latest;
    }
}
