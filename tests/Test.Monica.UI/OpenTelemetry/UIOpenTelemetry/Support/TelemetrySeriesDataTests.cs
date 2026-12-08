using AwesomeAssertions;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;
using Xunit;

namespace Test.Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

public sealed class TelemetrySeriesDataTests
{
    [Fact]
    public void LogBuckets_ShouldAssignSharedEdgesOnlyToTheLowerInterval()
    {
        var time = DateTimeOffset.UnixEpoch;
        MetricPointSnapshot[] points = [new(time, 1), new(time, 2), new(time, 5), new(time, 10), new(time, double.NaN)];

        var buckets = TelemetrySeriesData.BuildLogBuckets(points);

        buckets.Select(bucket => bucket.UpperBound).Should().Equal(2, 5, 10);
        buckets.Select(bucket => bucket.Count).Should().Equal(2L, 1L, 1L);
        TelemetrySeriesData.BucketIndex(2, buckets).Should().Be(0);
        TelemetrySeriesData.BucketIndex(5, buckets).Should().Be(1);
        TelemetrySeriesData.BucketIndex(double.NaN, buckets).Should().BeNull();
    }
}
