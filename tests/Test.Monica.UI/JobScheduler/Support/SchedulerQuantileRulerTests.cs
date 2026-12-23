using Monica.JobScheduler.UI.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class SchedulerQuantileRulerTests
{
    [Fact]
    public void Position_WhenMeasurementsSpanOrdersOfMagnitude_ShouldProjectEqualRatiosEqually()
    {
        var ruler = new SchedulerQuantileRuler(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(100000));

        Assert.True(ruler.Logarithmic);
        Assert.Equal(2d, ruler.Position(ruler.Minimum));
        Assert.Equal(26d, ruler.Position(TimeSpan.FromMilliseconds(100)), 8);
        Assert.Equal(50d, ruler.Position(TimeSpan.FromMilliseconds(1000)), 8);
        Assert.Equal(74d, ruler.Position(TimeSpan.FromMilliseconds(10000)), 8);
        Assert.Equal(98d, ruler.Position(ruler.Maximum));
    }

    [Theory]
    [InlineData(0, 1000)]
    [InlineData(100, 999)]
    public void Position_WhenMinimumIsZeroOrRatioBelowTen_ShouldUseLinearScale(int minimum, int maximum)
    {
        var ruler = new SchedulerQuantileRuler(TimeSpan.FromMilliseconds(minimum), TimeSpan.FromMilliseconds(maximum));
        Assert.False(ruler.Logarithmic);
        Assert.Equal(50d, ruler.Position((ruler.Minimum + ruler.Maximum) / 2));
    }

    [Fact]
    public void Position_WhenRatioReachesTen_ShouldUseLogarithmicScale()
    {
        var ruler = new SchedulerQuantileRuler(TimeSpan.FromTicks(1), TimeSpan.FromTicks(10));
        Assert.True(ruler.Logarithmic);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Position_WhenAllDurationsAreEqual_ShouldCenterCoincidentPins(int seconds)
    {
        var duration = TimeSpan.FromSeconds(seconds);
        Assert.Equal(50d, new SchedulerQuantileRuler(duration, duration).Position(duration));
    }

    [Fact]
    public void Create_WhenMeasurementsAreUnavailable_ShouldNotInventBounds()
    {
        Assert.Null(SchedulerQuantileRuler.Create(new()));
        Assert.Null(SchedulerQuantileRuler.Create(new() { Count = 2, Minimum = TimeSpan.Zero, P50 = TimeSpan.Zero }));
        var actual = SchedulerQuantileRuler.Create(new() { Count = 2, Minimum = TimeSpan.Zero, Maximum = TimeSpan.FromSeconds(1) });
        Assert.Equal(new SchedulerQuantileRuler(TimeSpan.Zero, TimeSpan.FromSeconds(1)), actual);
    }
}
