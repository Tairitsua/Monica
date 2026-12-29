using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Monica.EventBus.Kafka.Models;
using static Monica.EventBus.Kafka.Providers.ConfluentKafka.ConfluentKafkaOffsetMetricsProvider;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Providers.ConfluentKafka;

public class ConfluentKafkaOffsetMetricsProviderTests
{
    [Theory]
    [InlineData(100L, 800L, 400L, 400L)]
    [InlineData(500L, 400L, 0L, 400L)]
    [InlineData(600L, 300L, 0L, 300L)]
    [InlineData(900L, 0L, 0L, 0L)]
    [InlineData(901L, null, 0L, null)]
    [InlineData(null, null, null, null)]
    public void CreatePartitionMetrics_WhenSampling_ShouldSeparateGapFromRetainedLag(
        long? current, long? lag, long? gap, long? readable)
    {
        var result = CreatePartitionMetrics(new() { EarliestOffset = 500, LatestOffset = 900 }, new(current));
        Assert.Equal(lag, result.Lag);
        Assert.Equal(gap, result.OffsetGap);
        Assert.Equal(readable, result.ReadableLag);
        Assert.Equal(current > 900 ? "CommitAheadOfSample" : null, result.ErrorCode);
    }

    [Theory]
    [InlineData(null, 900L, null)]
    [InlineData(500L, null, 400L)]
    [InlineData(500L, 400L, null)]
    public void CreatePartitionMetrics_WhenWatermarksAreIncomplete_ShouldWithholdLag(long? low, long? high, long? gap)
    {
        var result = CreatePartitionMetrics(new() { EarliestOffset = low, LatestOffset = high }, new(100));
        Assert.Null(result.Lag);
        Assert.Null(result.ReadableLag);
        Assert.Equal(gap, result.OffsetGap);
    }

    [Fact]
    public async Task ReadOffsetBatchAsync_WhenOnePartitionFails_ShouldRetainOtherResultsAndRespectCancellation()
    {
        var good = new TopicPartition("active", 0);
        var bad = new TopicPartition("unavailable", 0);
        var request = Task.FromException<ListOffsetsResult>(new ListOffsetsException(new()
        {
            ResultInfos =
            [
                new() { TopicPartitionOffsetError = new(good, 45, new Error(ErrorCode.NoError)) },
                new() { TopicPartitionOffsetError = new(bad, -1, new Error(ErrorCode.LeaderNotAvailable)) }
            ]
        }));
        var offsets = new Dictionary<TopicPartition, SampledOffset>();
        await ReadOffsetBatchAsync(request, [good, bad], offsets, TestContext.Current.CancellationToken);
        Assert.Equal(new SampledOffset(45), offsets[good]);
        Assert.Equal(new SampledOffset(null, "LeaderNotAvailable"), offsets[bad]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadOffsetBatchAsync(request, [good, bad], offsets, new(true)));
    }

    [Fact]
    public async Task ReadOffsetBatchAsync_WhenOneBatchTimesOut_ShouldKeepEarlierBatches()
    {
        var good = new TopicPartition("orders", 0);
        var bad = new TopicPartition("orders", 1);
        var offsets = new Dictionary<TopicPartition, SampledOffset> { [good] = new(0) };
        var timeout = Task.FromException<ListOffsetsResult>(new KafkaException(new Error(ErrorCode.RequestTimedOut)));
        await ReadOffsetBatchAsync(timeout, [bad], offsets, TestContext.Current.CancellationToken);
        Assert.Equal(new SampledOffset(0), offsets[good]);
        Assert.Equal(new SampledOffset(null, "RequestTimedOut"), offsets[bad]);
    }

    [Fact]
    public void CreatePerformanceOffsetTotals_WhenWatermarkMissing_ShouldKeepHealthyTopicAndWithholdPartialTotals()
    {
        var good = new TopicPartition("active", 0);
        var bad = new TopicPartition("unavailable", 0);
        var totals = CreatePerformanceOffsetTotals(
            [new() { TopicName = good.Topic, Partitions = 1 }, new() { TopicName = bad.Topic, Partitions = 1 }],
            new Dictionary<TopicPartition, KafkaTopicPartitionBacklog>
            {
                [good] = new() { EarliestOffset = 10, LatestOffset = 50 },
                [bad] = new() { ErrorCode = "LeaderNotAvailable", LatestOffset = 40 }
            },
            [new() { TopicName = good.Topic, TotalCurrentOffset = 39, TotalLag = 11 }], true, new HashSet<string>());
        Assert.False(totals.AreTopicOffsetsComplete);
        Assert.Null(totals.TotalLag);
        Assert.Null(totals.TotalRetainedMessageCount);
        Assert.Equal(11, totals.TopicTotals[0].TotalLag);
        Assert.Equal(40, totals.TopicTotals[0].TotalRetainedMessageCount);
        Assert.Null(totals.TopicTotals[1].TotalLogEndOffset);
    }

    [Theory]
    [InlineData(null, 1, null, true)]
    [InlineData(1, 1, null, true)]
    [InlineData(1, 2, "BrokerNotAvailable", true)]
    [InlineData(1, 2, null, false)]
    public void TopicSummary_WhenInspectingPartitions_ShouldDistinguishRiskFromMissingMetadata(
        int? leader, int inSync, string? error, bool expected)
    {
        var topic = new KafkaTopicSummary { PartitionMetadata = [new(0, leader, 2, inSync, error)] };
        Assert.True(topic.IsMetadataAvailable);
        Assert.Equal(expected, topic.HasMetadataIssues);
    }
}
