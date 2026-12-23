using AwesomeAssertions;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Services;

public sealed class KafkaPerformanceCacheTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Record_WhenMetadataValidityIsSet_ShouldPreserveItInDetachedReads(bool hasMetadata)
    {
        var slot = new KafkaPerformanceCache().For(new KafkaClusterConfig { ClusterId = "primary" });
        var snapshot = new KafkaPerformanceSnapshot { ClusterId = "primary", HasMetadataSnapshot = hasMetadata };

        slot.Record(snapshot);
        snapshot.HasMetadataSnapshot = !hasMetadata;
        var firstRead = slot.Read();
        firstRead!.HasMetadataSnapshot.Should().Be(hasMetadata);
        firstRead.HasMetadataSnapshot = !hasMetadata;
        var secondRead = slot.Read();

        secondRead!.HasMetadataSnapshot.Should().Be(hasMetadata);
    }

    [Fact]
    public void Record_WhenOffsetsArePartial_ShouldDisplayGapsAndKeepTheLastCompleteBaseline()
    {
        var slot = new KafkaPerformanceCache().For(new KafkaClusterConfig { ClusterId = "primary" });
        var start = DateTimeOffset.UnixEpoch;
        slot.Record(new() { CapturedAt = start, TotalLogEndOffset = 100, TotalConsumerCommittedOffset = 50 });
        slot.Record(new() { CapturedAt = start.AddSeconds(5), TotalLogEndOffset = 120 });
        var partial = slot.Read()!;
        Assert.Equal(4d, partial.MessageWriteRatePerSecond);
        Assert.Null(partial.MessageConsumeRatePerSecond);
        Assert.Null(partial.TotalConsumerCommittedOffset);

        slot.Record(new() { CapturedAt = start.AddSeconds(1), TotalLogEndOffset = 1000, TotalConsumerCommittedOffset = 1000 });
        slot.Record(new() { CapturedAt = start.AddSeconds(10), TotalConsumerCommittedOffset = 70 });
        Assert.Null(slot.Read()!.MessageWriteRatePerSecond);
        slot.Record(new() { CapturedAt = start.AddSeconds(300), TotalLogEndOffset = 1000, TotalConsumerCommittedOffset = 650 });
        var recovered = slot.Read()!;
        Assert.Equal(3d, recovered.MessageWriteRatePerSecond);
        Assert.Equal(2d, recovered.MessageConsumeRatePerSecond);
    }

    [Fact]
    public void Record_WhenTargetsChangeOrSamplesFinishLate_ShouldNeverReuseAnOlderBaseline()
    {
        var cache = new KafkaPerformanceCache();
        var cluster = new KafkaClusterConfig { ClusterId = "primary", BootstrapServers = "old:9092" };
        var old = cache.For(cluster);
        var now = DateTimeOffset.UtcNow;
        old.Record(new() { CapturedAt = now });
        old.Record(new() { CapturedAt = now.AddSeconds(-1) });
        Assert.Equal(now, cache.For(cluster).Read()!.CapturedAt);

        cluster.BootstrapServers = "new:9092";
        var current = cache.For(cluster);
        old.Record(new() { CapturedAt = now.AddSeconds(1) });
        Assert.Null(current.Read());
        Assert.Same(current, cache.For(cluster));
        cluster.UpdatedAt = now;
        Assert.NotSame(current, cache.For(cluster));
        cache.For(cluster).Record(new() { CapturedAt = now });
        cache.Forget(cluster.ClusterId);
        Assert.Null(cache.For(cluster).Read());
    }
}
