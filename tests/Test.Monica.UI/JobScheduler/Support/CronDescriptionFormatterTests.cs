using System.Globalization;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core.Modularity.Extensions;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Monica.JobScheduler.Utils;
using Monica.Modules;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class CronDescriptionFormatterTests
{
    [Fact]
    public void Describe_WhenUsingCommonCadencesAndMacros_ShouldMatchCronosTimeFields()
    {
        using var culture = new CultureScope("en-US");
        using var host = CreateLocalizationHost();
        var localizer = host.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        (string Expression, string Expected)[] examples =
        [
            ("* * * * *", "Every minute"),
            ("  */5 * * * *  ", "Every 5 minutes"),
            ("0 * * * *", "Every hour"),
            ("0 12 * * *", "Every day at 12:00"),
            ("0 9 * * MON-FRI", "At 09:00, on Monday through Friday"),
            ("0 0 1 * *", "At 00:00, on day 1 of the month"),
            ("0 */5 * * * *", "Every 5 minutes"),
            ("0 */15 * * * *", "Every 15 minutes"),
            ("*/10 * * * * *", "Every 10 seconds"),
            ("5 30 14 * * *", "Every day at 14:30:05"),
            ("0 */6 * * *", "Every 6 hours"),
            ("@daily", "Every day at 00:00"),
            ("@MIDNIGHT", "Every day at 00:00"),
            ("@hourly", "Every hour"),
            ("@weekly", "At 00:00, on Sunday"),
            ("@monthly", "At 00:00, on day 1 of the month"),
            ("@yearly", "At 00:00, on day 1 of the month, in January"),
            ("@annually", "At 00:00, on day 1 of the month, in January"),
            ("@every_minute", "Every minute"),
            ("@EVERY_SECOND", "Every second")
        ];
        foreach (var (expression, expected) in examples)
            CronDescriptionFormatter.DescribeOrNull(expression, localizer).Should().Be(expected, expression);
    }

    [Fact]
    public void Describe_WhenStepsDoNotDivideTheCycle_ShouldDescribeActualFiringValues()
    {
        using var culture = new CultureScope("en-US");
        using var host = CreateLocalizationHost();
        var localizer = host.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        CronDescriptionFormatter.DescribeOrNull("*/24 * * * *", localizer).Should().Be("At minutes 0, 24, and 48 past the hour");
        CronHelper.Parse("*/24 * * * *").GetOccurrences(start, start.AddHours(1), TimeZoneInfo.Utc)
            .Select(time => time.Minute).Should().Equal(0, 24, 48);
        CronDescriptionFormatter.DescribeOrNull("*/24 * * * * *", localizer).Should().Be("At seconds 0, 24, and 48 of the minute");
        CronHelper.Parse("*/24 * * * * *").GetOccurrences(start, start.AddMinutes(1), TimeZoneInfo.Utc)
            .Select(time => time.Second).Should().Equal(0, 24, 48);
        CronDescriptionFormatter.DescribeOrNull("0 */5 * * *", localizer).Should().Be("At 00:00, 05:00, 10:00, 15:00, and 20:00");
        CronHelper.Parse("0 */5 * * *").GetOccurrences(start, start.AddDays(1), TimeZoneInfo.Utc)
            .Select(time => time.Hour).Should().Equal(0, 5, 10, 15, 20);
        CronDescriptionFormatter.DescribeOrNull("1-10/3,45 * * * *", localizer).Should().Be("At minutes 1, 4, 7, 10, and 45 past the hour");
        CronHelper.Parse("1-10/3,45 * * * *").GetOccurrences(start, start.AddHours(1), TimeZoneInfo.Utc)
            .Select(time => time.Minute).Should().Equal(1, 4, 7, 10, 45);
        CronDescriptionFormatter.DescribeOrNull("10/15 * * * *", localizer).Should().Be("At minutes 10, 25, 40, and 55 past the hour");
    }

    [Fact]
    public void Describe_WhenValuesWrapOrUseNames_ShouldMatchCronosSelectedValues()
    {
        using var culture = new CultureScope("en-US");
        using var host = CreateLocalizationHost();
        var localizer = host.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        CronDescriptionFormatter.DescribeOrNull("0 23-1 * * *", localizer).Should().Be("At 00:00, 01:00, and 23:00");
        CronHelper.Parse("0 23-1 * * *").GetOccurrences(start, start.AddDays(1), TimeZoneInfo.Utc)
            .Select(time => time.Hour).Should().Equal(0, 1, 23);
        CronDescriptionFormatter.DescribeOrNull("0 0 * NOV-FEB FRI-MON", localizer)
            .Should().Be("At 00:00, on Sunday, Monday, Friday, and Saturday, in January, February, November, and December");
        CronHelper.Parse("0 0 * NOV-FEB FRI-MON").GetOccurrences(start, start.AddDays(7), TimeZoneInfo.Utc)
            .Select(time => time.DayOfWeek).Should().Equal(DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday);
        CronDescriptionFormatter.DescribeOrNull("0 0 * jan-mar/2 mon-fri/2", localizer)
            .Should().Be("At 00:00, on Monday, Wednesday, and Friday, in January and March");
        // Cronos handles the Sunday alias before expanding reversed and stepped ranges.
        CronDescriptionFormatter.DescribeOrNull("0 0 * * 7-2/2", localizer).Should().Be("At 00:00, on Tuesday");
        CronHelper.Parse("0 0 * * 7-2/2").GetNextOccurrence(start, TimeZoneInfo.Utc)!.Value.DayOfWeek.Should().Be(DayOfWeek.Tuesday);
        foreach (var expression in new[] { "0 0 * * 0", "0 0 * * 7", "0 0 ? * SUN", "0 0 * * SUN,7" })
            CronDescriptionFormatter.DescribeOrNull(expression, localizer).Should().Be("At 00:00, on Sunday", expression);
        CronDescriptionFormatter.DescribeOrNull("0 0 1,15 * ?", localizer).Should().Be("At 00:00, on days 1 and 15 of the month");
    }

    [Fact]
    public void Describe_WhenCalendarOperatorsAreUsed_ShouldDescribeNearestLastAndOrdinalDays()
    {
        using var culture = new CultureScope("en-US");
        using var host = CreateLocalizationHost();
        var localizer = host.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();

        (string Field, string Expected, int Month, int Day)[] examples =
        [
            ("L * *", "on the last day of the month", 1, 31),
            ("L-3 * *", "on the day 3 days before the last day of the month", 1, 28),
            ("L-1 * *", "on the day before the last day of the month", 1, 30),
            ("LW * *", "on the last weekday of the month", 1, 30),
            ("15W * *", "on the weekday nearest day 15 of the month", 2, 16),
            ("L-5W * *", "on the weekday nearest the day 5 days before the last day of the month", 4, 24),
            ("L-1W * *", "on the weekday nearest the day before the last day of the month", 1, 30),
            ("* * 5L", "on the last Friday of the month", 1, 30),
            ("* * FRIL", "on the last Friday of the month", 1, 30),
            ("* * 5#2", "on the second Friday of the month", 1, 9),
            ("* * FRI#2", "on the second Friday of the month", 1, 9)
        ];
        foreach (var (field, expected, month, day) in examples)
        {
            var expression = $"0 0 {field}";
            CronDescriptionFormatter.DescribeOrNull(expression, localizer).Should().Be($"At 00:00, {expected}", expression);
            var start = new DateTimeOffset(2026, month, 1, 0, 0, 0, TimeSpan.Zero);
            CronHelper.Parse(expression).GetNextOccurrence(start, TimeZoneInfo.Utc).Should()
                .Be(new DateTimeOffset(2026, month, day, 0, 0, 0, TimeSpan.Zero), expression);
        }
    }

    [Theory]
    [InlineData("en-US", "At 09:00, on day 1 of the month and on Monday, in January", "At minutes 0, 24, and 48 past the hour")]
    [InlineData("zh-CN", "09:00，每月 1 日且为星期一，在一月", "第 0、24、48 分钟")]
    [InlineData("zh-TW", "09:00，每月 1 日且为星期一，在一月", "第 0、24、48 分钟")]
    [InlineData("fr-FR", "At 09:00, on day 1 of the month and on Monday, in January", "At minutes 0, 24, and 48 past the hour")]
    [InlineData("", "At 09:00, on day 1 of the month and on Monday, in January", "At minutes 0, 24, and 48 past the hour")]
    public void Describe_WhenCultureVaries_ShouldUseBilingualResourcesAndRestoreCallerCulture(
        string cultureName, string expected, string expectedStep)
    {
        using var culture = new CultureScope(cultureName);
        using var host = CreateLocalizationHost();
        var localizer = host.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        CronDescriptionFormatter.DescribeOrNull("0 9 1 JAN MON", localizer).Should().Be(expected);
        CronDescriptionFormatter.DescribeOrNull("*/24 * * * *", localizer).Should().Be(expectedStep);
        CultureInfo.CurrentUICulture.Name.Should().Be(cultureName);

        var occurrence = CronHelper.Parse("0 9 1 * MON")
            .GetNextOccurrence(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc)!.Value;
        occurrence.Day.Should().Be(1);
        occurrence.DayOfWeek.Should().Be(DayOfWeek.Monday);
    }

    [Fact]
    public void Describe_WhenExpressionIsInvalid_ShouldReturnNoDescription()
    {
        using var host = CreateLocalizationHost();
        var localizer = host.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        foreach (var expression in new string?[] { null, "", " ", "not cron", "*/0 * * * *", "0 25 * * *", "0 0 * * 8", "@unknown", "0 0 * * FRI#6" })
        {
            CronDescriptionFormatter.TryDescribe(expression, localizer, out var description).Should().BeFalse();
            description.Should().BeNull();
            CronDescriptionFormatter.DescribeOrNull(expression, localizer).Should().BeNull();
        }
    }

    private static IHost CreateLocalizationHost()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            // Exercise the actual JSON resources even when the host defaults to Chinese.
            monica.AddLocalization(options => options.DefaultCulture = "zh-CN").AddResource<JobSchedulerResource>();
        });
        return builder.Build();
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;
        private readonly CultureInfo _originalUiCulture = CultureInfo.CurrentUICulture;

        internal CultureScope(string name)
        {
            var culture = CultureInfo.GetCultureInfo(name);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _originalCulture;
            CultureInfo.CurrentUICulture = _originalUiCulture;
        }
    }
}
