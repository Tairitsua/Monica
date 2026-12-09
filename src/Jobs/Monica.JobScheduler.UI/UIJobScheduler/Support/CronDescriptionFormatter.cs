using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Cronos;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.Utils;

namespace Monica.JobScheduler.UI.UIJobScheduler.Support;

/// <summary>Describes the time and calendar fields accepted by the scheduler's Cronos parser.</summary>
internal static class CronDescriptionFormatter
{
    internal static string? DescribeOrNull(string? expression, IStringLocalizer<JobSchedulerResource> localizer) =>
        TryDescribe(expression, localizer, out var description) ? description : null;

    internal static bool TryDescribe(
        string? expression,
        IStringLocalizer<JobSchedulerResource> localizer,
        [NotNullWhen(true)] out string? description)
    {
        description = null;
        if (string.IsNullOrWhiteSpace(expression)) return false;

        CronExpression parsed;
        try
        {
            parsed = CronHelper.Parse(expression.Trim());
        }
        catch (CronFormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }

        // Cronos expands macros, names, ranges (including reversed ranges), and steps into its actual
        // selected values. Use that representation instead of interpreting the input with a second parser.
        var fields = parsed.ToString().Split(' ');
        var offset = fields.Length == 6 ? 1 : 0;
        var seconds = offset == 1 ? fields[0] : "0";

        // The JSON resources are zh-CN and en-US, regardless of the host's default fallback culture.
        var previous = CultureInfo.CurrentUICulture;
        var culture = CultureInfo.GetCultureInfo(previous.TwoLetterISOLanguageName == "zh" ? "zh-CN" : "en-US");
        CultureInfo.CurrentUICulture = culture;
        try
        {
            description = new Renderer(localizer).Describe(seconds, fields[offset], fields[offset + 1],
                fields[offset + 2], fields[offset + 3], fields[offset + 4]);
            return true;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private sealed class Renderer(IStringLocalizer<JobSchedulerResource> localizer)
    {
        internal string Describe(string second, string minute, string hour, string day, string month, string weekday)
        {
            var dayOfMonth = DescribeDayOfMonth(day);
            var dayOfWeek = DescribeDayOfWeek(weekday);
            var dates = dayOfMonth is not null && dayOfWeek is not null
                ? localizer["CronDescription:Date:Both", dayOfMonth, dayOfWeek].Value
                : dayOfMonth ?? dayOfWeek;
            var result = DescribeTime(second, minute, hour, dates is null && month == "*");
            if (dates is not null) result = Append(result, dates);
            if (month != "*") result = Append(result, localizer["CronDescription:Date:InMonths",
                FormatValues(month, MonthName)]);
            return result;
        }

        private string DescribeTime(string second, string minute, string hour, bool unrestrictedDate)
        {
            if (TryValue(second, out var sec) && TryValue(minute, out var min) && TryValue(hour, out var hr))
            {
                var time = Clock(hr, min, sec);
                return unrestrictedDate
                    ? localizer["CronDescription:Time:EveryDayAt", time]
                    : localizer["CronDescription:Time:At", time];
            }

            if (second == "0" && minute == "0")
            {
                if (hour == "*") return localizer["CronDescription:Time:EveryHour"];
                if (TryInterval(hour, 24, out var step))
                    return localizer["CronDescription:Time:EveryHours", step];
            }

            if (hour != "*" && TryValue(second, out sec) && TryValue(minute, out min))
                return localizer["CronDescription:Time:At", Join(Values(hour).Select(h => Clock(h, min, sec)).ToArray())];

            string result;
            if (second == "0")
            {
                result = minute == "*" ? localizer["CronDescription:Time:EveryMinute"]
                    : TryInterval(minute, 60, out var step) ? localizer["CronDescription:Time:EveryMinutes", step]
                    : DescribeMinutes(minute);
            }
            else
            {
                result = second == "*" ? localizer["CronDescription:Time:EverySecond"]
                    : TryInterval(second, 60, out var step) ? localizer["CronDescription:Time:EverySeconds", step]
                    : TryValue(second, out var value)
                        ? localizer["CronDescription:Time:AtSecond", value]
                        : localizer["CronDescription:Time:AtSeconds", FormatValues(second, Number)];
                if (minute != "*")
                    result = Append(result, TryValue(minute, out var minuteValue)
                        ? localizer["CronDescription:Time:DuringMinute", minuteValue]
                        : localizer["CronDescription:Time:DuringMinutes", FormatValues(minute, Number)]);
            }

            if (hour != "*")
                result = Append(result, TryValue(hour, out var value)
                    ? localizer["CronDescription:Time:DuringHour", value]
                    : localizer["CronDescription:Time:DuringHours", FormatValues(hour, Number)]);
            return result;
        }

        private string DescribeMinutes(string minute) => TryValue(minute, out var value)
            ? localizer["CronDescription:Time:AtMinute", value]
            : localizer["CronDescription:Time:AtMinutes", FormatValues(minute, Number)];

        private string? DescribeDayOfMonth(string field)
        {
            if (field == "*") return null;
            if (field == "L") return localizer["CronDescription:Date:LastDay"];
            if (field == "LW") return localizer["CronDescription:Date:LastWeekday"];
            if (field.StartsWith("L-", StringComparison.Ordinal))
            {
                var offset = int.Parse(field.TrimEnd('W').AsSpan(2), CultureInfo.InvariantCulture);
                if (field.EndsWith('W'))
                    return offset == 1
                        ? localizer["CronDescription:Date:WeekdayBeforeLastDay"]
                        : localizer["CronDescription:Date:WeekdayBeforeLastDays", offset];
                return offset == 1
                    ? localizer["CronDescription:Date:BeforeLastDay"]
                    : localizer["CronDescription:Date:BeforeLastDays", offset];
            }
            if (field.EndsWith('W'))
                return localizer["CronDescription:Date:NearestWeekday",
                    int.Parse(field.AsSpan(0, field.Length - 1), CultureInfo.InvariantCulture)];

            return TryValue(field, out var day)
                ? localizer["CronDescription:Date:OnDay", day]
                : localizer["CronDescription:Date:OnDays", FormatValues(field, Number)];
        }

        private string? DescribeDayOfWeek(string field)
        {
            if (field == "*") return null;
            if (field.EndsWith('L'))
                return localizer["CronDescription:Date:LastNamedWeekday",
                    WeekdayName(int.Parse(field.AsSpan(0, field.Length - 1), CultureInfo.InvariantCulture))];

            var hash = field.IndexOf('#');
            if (hash >= 0)
            {
                var day = int.Parse(field.AsSpan(0, hash), CultureInfo.InvariantCulture);
                var ordinal = int.Parse(field.AsSpan(hash + 1), CultureInfo.InvariantCulture);
                return localizer["CronDescription:Date:NthWeekday", localizer[$"CronDescription:Ordinals:{ordinal}"].Value, WeekdayName(day)];
            }
            return localizer["CronDescription:Date:OnWeekdays", FormatValues(field, WeekdayName)];
        }

        private string WeekdayName(int value) => localizer[$"Policy:Schedule:Weekdays:{value}"];
        private string MonthName(int value) => localizer[$"CronDescription:Months:{value}"];
        private string Append(string description, string condition) => localizer["CronDescription:Append", description, condition];

        private string FormatValues(string field, Func<int, string> format)
        {
            var values = Values(field);
            var items = new List<string>();
            for (var i = 0; i < values.Length; i++)
            {
                var end = i;
                while (end + 1 < values.Length && values[end + 1] == values[end] + 1) end++;
                if (end - i >= 2)
                {
                    items.Add(localizer["CronDescription:List:Range", format(values[i]), format(values[end])]);
                    i = end;
                }
                else
                {
                    items.Add(format(values[i]));
                }
            }
            return Join(items);
        }

        private string Join(IReadOnlyList<string> items) => items.Count switch
        {
            1 => items[0],
            2 => localizer["CronDescription:List:Pair", items[0], items[1]],
            _ => localizer["CronDescription:List:Last",
                string.Join(localizer["CronDescription:List:Separator"].Value, items.Take(items.Count - 1)), items[^1]]
        };
    }

    private static bool TryValue(string field, out int value) =>
        int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static int[] Values(string field) =>
        field.Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();

    private static bool TryInterval(string field, int cycle, out int step)
    {
        step = 0;
        if (!field.Contains(',')) return false;
        var values = Values(field);
        step = values[1];
        // "Every N" is only accurate across the field boundary for a complete, evenly dividing cycle.
        if (values[0] != 0 || step == 0 || cycle % step != 0 || values.Length != cycle / step) return false;
        for (var i = 1; i < values.Length; i++)
        {
            if (values[i] != i * step) return false;
        }
        return true;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Clock(int hour, int minute, int second) =>
        second == 0
            ? FormattableString.Invariant($"{hour:00}:{minute:00}")
            : FormattableString.Invariant($"{hour:00}:{minute:00}:{second:00}");
}
