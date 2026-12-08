using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Support;

public sealed class SchedulerQuantileRulerTests
{
    [Fact]
    public void Place_WhenMeasurementsSpanOrdersOfMagnitude_ShouldUseLogOnePlusAcrossActualBounds()
    {
        var pins = SchedulerQuantileRuler.Place(new JobExecutionDurationStatistics
        {
            Count = 100,
            Minimum = TimeSpan.FromMilliseconds(9),
            Maximum = TimeSpan.FromMilliseconds(99999),
            P50 = TimeSpan.FromMilliseconds(99),
            P90 = TimeSpan.FromMilliseconds(999),
            P95 = TimeSpan.FromMilliseconds(9999),
            P99 = TimeSpan.FromMilliseconds(99999)
        });

        Assert.Equal(new[] { 50, 90, 95, 99 }, pins.Select(pin => pin.Percentile));
        Assert.Equal(new[] { 25d, 50d, 75d, 100d }, pins.Select(pin => Math.Round(pin.Position, 8)));
        Assert.All(pins, pin => Assert.Equal(0, pin.Lane));
    }

    [Fact]
    public void Place_WhenAdjacentQuantilesCluster_ShouldAlternateSidesAndUseAdditionalTiers()
    {
        var pins = SchedulerQuantileRuler.Place(new JobExecutionDurationStatistics
        {
            Count = 4,
            Minimum = TimeSpan.Zero,
            Maximum = TimeSpan.FromMilliseconds(10000),
            P50 = TimeSpan.FromMilliseconds(1000),
            P90 = TimeSpan.FromMilliseconds(1100),
            P95 = TimeSpan.FromMilliseconds(1200),
            P99 = TimeSpan.FromMilliseconds(1250)
        });

        Assert.Equal(new[] { 0, 1, 2, 3 }, pins.Select(pin => pin.Lane));
        Assert.Equal(4, pins.Select(pin => pin.Lane).Distinct().Count());
    }

    [Fact]
    public void Place_WhenAllDurationsAreZero_ShouldCenterAndSeparateCoincidentPins()
    {
        var pins = SchedulerQuantileRuler.Place(new JobExecutionDurationStatistics
        {
            Count = 1,
            Minimum = TimeSpan.Zero,
            Maximum = TimeSpan.Zero,
            P50 = TimeSpan.Zero,
            P90 = TimeSpan.Zero,
            P95 = TimeSpan.Zero,
            P99 = TimeSpan.Zero
        });

        Assert.All(pins, pin => Assert.Equal(50d, pin.Position));
        Assert.Equal(new[] { 0, 1, 2, 3 }, pins.Select(pin => pin.Lane));
    }

    [Fact]
    public void Place_WhenMeasurementsAreUnavailable_ShouldNotInventPins()
    {
        Assert.Empty(SchedulerQuantileRuler.Place(new()));
        Assert.Empty(SchedulerQuantileRuler.Place(new() { Count = 2, Minimum = TimeSpan.Zero, P50 = TimeSpan.Zero }));
        var pins = SchedulerQuantileRuler.Place(new JobExecutionDurationStatistics
        {
            Count = 2, Minimum = TimeSpan.Zero, Maximum = TimeSpan.FromSeconds(1), P50 = TimeSpan.Zero
        });
        var pin = Assert.Single(pins);
        Assert.Equal(50, pin.Percentile);
        Assert.Equal(0d, pin.Position);
    }
}
