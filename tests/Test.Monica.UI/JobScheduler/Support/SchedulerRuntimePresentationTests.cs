using Monica.JobScheduler.UI.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class SchedulerRuntimePresentationTests
{
    [Fact]
    public void FormatExactInterval_WhenReadableRoundingWouldLosePrecision_ShouldPreserveTicks()
    {
        var interval = TimeSpan.FromTicks(123456789);
        var exact = SchedulerRuntimePresentation.FormatExactInterval(interval);

        Assert.Equal("00:00:12.3456789", exact);
        Assert.Equal(interval, TimeSpan.ParseExact(exact, "c", System.Globalization.CultureInfo.InvariantCulture));
    }
}
