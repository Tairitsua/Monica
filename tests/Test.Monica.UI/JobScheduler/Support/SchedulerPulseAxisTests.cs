using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class SchedulerPulseAxisTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(97)]
    [InlineData(100)]
    public void MinimumLabelTrackWidth_WhenTickTouchesExtremeTrackEdges_ShouldExcludeLabel(double tick)
    {
        Assert.Null(SchedulerPulseAxis.MinimumLabelTrackWidth(tick, 80));
    }

    [Theory]
    [InlineData(80)]
    [InlineData(70)]
    [InlineData(81)]
    public void MinimumLabelTrackWidth_WhenTickCollidesWithNowFlag_ShouldExcludeLabel(double tick)
    {
        Assert.Null(SchedulerPulseAxis.MinimumLabelTrackWidth(tick, 80));
    }

    [Theory]
    [InlineData(10, 240)]
    [InlineData(90, 240)]
    [InlineData(60, 960)]
    public void MinimumLabelTrackWidth_WhenClearanceDependsOnTrackSize_ShouldAdmitFirstSafeWidth(double tick, int width)
    {
        Assert.Equal(width, SchedulerPulseAxis.MinimumLabelTrackWidth(tick, 80));
    }
}
