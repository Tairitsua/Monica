using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;
using Monica.EventBus.Kafka.Abstractions;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services.Support;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Providers.ConfluentKafka;

/// <summary>
/// Confluent Kafka implementation of read-only offset metric sampling.
/// </summary>
internal sealed partial class ConfluentKafkaOffsetMetricsProvider(IOptions<ModuleKafkaManagementOption> options)
    : IKafkaOffsetMetricsProvider
{
    private ModuleKafkaManagementOption Option => options.Value;

    public async Task<KafkaTopicBacklogSnapshot> CaptureTopicBacklogAsync(
        KafkaClusterConfig cluster,
        string topicName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topicName);
        cancellationToken.ThrowIfCancellationRequested();

        using var admin = CreateAdminClient(cluster);
        var normalizedTopicName = topicName.Trim();
        var partitions = ResolvePartitions(admin, normalizedTopicName);
        var snapshots = await CaptureTopicBacklogsAsync(admin, cluster.ClusterId, partitions, cancellationToken);
        return snapshots.FirstOrDefault(snapshot => string.Equals(snapshot.TopicName, normalizedTopicName, StringComparison.Ordinal))
               ?? throw new InvalidOperationException($"Kafka returned no partitions for topic {normalizedTopicName}.");
    }

    public async Task<IReadOnlyList<KafkaTopicBacklogSnapshot>> CaptureTopicBacklogsAsync(
        KafkaClusterConfig cluster,
        IReadOnlyList<KafkaTopicSummary> topics,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(topics);
        cancellationToken.ThrowIfCancellationRequested();

        var partitions = BuildTopicPartitions(topics);
        if (partitions.Count == 0)
        {
            return [];
        }

        using var admin = CreateAdminClient(cluster);
        var snapshots = await CaptureTopicBacklogsAsync(admin, cluster.ClusterId, partitions, cancellationToken);
        var snapshotsByTopic = snapshots.ToDictionary(
            snapshot => snapshot.TopicName,
            StringComparer.Ordinal);

        return topics
            .Where(topic => snapshotsByTopic.ContainsKey(topic.TopicName))
            .Select(topic => snapshotsByTopic[topic.TopicName])
            .ToList();
    }

    public async Task<KafkaPerformanceOffsetTotals> CapturePerformanceOffsetTotalsAsync(
        KafkaClusterConfig cluster,
        IReadOnlyList<KafkaTopicSummary> topics,
        IReadOnlyList<KafkaConsumerGroupSummary> consumerGroups,
        CancellationToken cancellationToken = default)
    {
        // Keep the fast dashboard and detailed consumer sampling on one set of offset semantics.
        var groups = consumerGroups.Where(group => !string.IsNullOrWhiteSpace(group.GroupId))
            .DistinctBy(group => group.GroupId.Trim(), StringComparer.Ordinal)
            .Select(group => new KafkaConsumerGroupDescription { GroupId = group.GroupId, State = group.State })
            .ToArray();
        var snapshot = await CaptureConsumerMetricsAsync(cluster, topics, groups, cancellationToken);
        return snapshot.PerformanceOffsetTotals!;
    }

    internal static KafkaPerformanceOffsetTotals CreatePerformanceOffsetTotals(
        IReadOnlyList<KafkaTopicSummary> topics,
        IReadOnlyDictionary<TopicPartition, KafkaTopicPartitionBacklog> watermarks,
        IReadOnlyList<KafkaConsumerGroupTopicMetrics> metrics,
        bool groupsComplete,
        IReadOnlySet<string> failedTopics)
    {
        var byTopic = metrics.ToLookup(metric => metric.TopicName, StringComparer.Ordinal);
        var totals = topics.Select(topic =>
        {
            var samples = Enumerable.Range(0, topic.Partitions)
                .Select(id => watermarks.GetValueOrDefault(new TopicPartition(topic.TopicName, id))).ToArray();
            var complete = topic.IsMetadataAvailable && samples.Length > 0 &&
                           samples.All(sample => sample?.RetainedMessageCount.HasValue == true);
            var commitsKnown = groupsComplete && !failedTopics.Contains(topic.TopicName);
            var groups = byTopic[topic.TopicName];
            return new KafkaTopicPerformanceOffsetTotals
            {
                TopicName = topic.TopicName,
                IsComplete = complete,
                TotalLogEndOffset = complete ? samples.Sum(sample => sample!.LatestOffset) : null,
                TotalRetainedMessageCount = complete ? samples.Sum(sample => sample!.RetainedMessageCount) : null,
                TotalConsumerCommittedOffset = commitsKnown ? SumOffsets(groups.Select(g => g.TotalCurrentOffset)) : null,
                TotalLag = complete && commitsKnown ? SumOffsets(groups.Select(g => g.TotalLag)) : null
            };
        }).ToArray();
        var topicsComplete = totals.All(topic => topic.IsComplete);
        var consumersComplete = groupsComplete && failedTopics.Count == 0 && topics.All(topic => topic.IsMetadataAvailable);
        return new KafkaPerformanceOffsetTotals
        {
            AreTopicOffsetsComplete = topicsComplete,
            AreConsumerOffsetsComplete = consumersComplete,
            TotalLogEndOffset = topicsComplete ? totals.Sum(topic => topic.TotalLogEndOffset!.Value) : 0,
            TotalRetainedMessageCount = topicsComplete ? totals.Sum(topic => topic.TotalRetainedMessageCount) : null,
            TotalConsumerCommittedOffset = consumersComplete ? SumOffsets(metrics.Select(metric => metric.TotalCurrentOffset)) : null,
            TotalLag = topicsComplete && consumersComplete ? SumOffsets(metrics.Select(metric => metric.TotalLag)) : null,
            TopicTotals = totals
        };
    }

    private IAdminClient CreateAdminClient(KafkaClusterConfig cluster)
    {
        if (!cluster.HasDirectKafkaAccess)
        {
            throw new InvalidOperationException(
                $"Kafka cluster '{cluster.ClusterId}' does not expose direct broker credentials to Monica.");
        }

        return new AdminClientBuilder(KafkaManagementClientFactory.BuildAdminConfig(cluster, Option)).Build();
    }

    private IConsumer<byte[], byte[]> CreateOffsetQueryConsumer(KafkaClusterConfig cluster, string groupId)
    {
        if (!cluster.HasDirectKafkaAccess)
        {
            throw new InvalidOperationException(
                $"Kafka cluster '{cluster.ClusterId}' does not expose direct broker credentials to Monica.");
        }

        var config = KafkaManagementClientFactory.BuildOffsetQueryConsumerConfig(cluster, Option, groupId);
        return new ConsumerBuilder<byte[], byte[]>(config).Build();
    }

    private IReadOnlyList<TopicPartition> ResolvePartitions(IAdminClient admin, string topicName)
    {
        var metadata = admin.GetMetadata(topicName, Option.AdminRequestTimeout);
        var topic = metadata.Topics.FirstOrDefault(item =>
            string.Equals(item.Topic, topicName, StringComparison.Ordinal));

        if (topic is null || topic.Error.Code != ErrorCode.NoError)
        {
            throw new InvalidOperationException($"Kafka topic '{topicName}' metadata is not available.");
        }

        return topic.Partitions
            .Select(partition => new TopicPartition(topicName, new Partition(partition.PartitionId)))
            .OrderBy(partition => partition.Partition.Value)
            .ToList();
    }

    private static IReadOnlyList<TopicPartition> BuildTopicPartitions(IEnumerable<KafkaTopicSummary> topics)
    {
        return topics
            .Where(topic => topic.IsMetadataAvailable && topic.Partitions > 0)
            .SelectMany(topic => Enumerable.Range(0, topic.Partitions)
                .Select(partition => new TopicPartition(topic.TopicName, new Partition(partition))))
            .ToList();
    }

    private async Task<IReadOnlyList<KafkaTopicBacklogSnapshot>> CaptureTopicBacklogsAsync(
        IAdminClient admin,
        string clusterId,
        IReadOnlyList<TopicPartition> partitions,
        CancellationToken cancellationToken)
    {
        if (partitions.Count == 0)
        {
            return [];
        }

        var capturedAt = DateTimeOffset.UtcNow;
        var watermarks = await ReadWatermarksAsync(admin, partitions, cancellationToken);
        return watermarks.GroupBy(pair => pair.Key.Topic, StringComparer.Ordinal)
            .Select(group => new KafkaTopicBacklogSnapshot
            {
                ClusterId = clusterId,
                TopicName = group.Key,
                CapturedAt = capturedAt,
                TotalRetainedMessageCount = SumOffsets(group.Select(pair => pair.Value.RetainedMessageCount)),
                Partitions = group.Select(pair => pair.Value).OrderBy(partition => partition.Partition).ToArray()
            })
            .OrderBy(snapshot => snapshot.TopicName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<Dictionary<TopicPartition, KafkaTopicPartitionBacklog>> ReadWatermarksAsync(
        IAdminClient admin, IReadOnlyList<TopicPartition> partitions, CancellationToken cancellationToken)
    {
        var earliest = await ReadOffsetsInBatchesAsync(admin, partitions, OffsetSpec.Earliest(), cancellationToken);
        var latest = await ReadOffsetsInBatchesAsync(admin, partitions, OffsetSpec.Latest(), cancellationToken);
        return partitions.ToDictionary(partition => partition, partition =>
        {
            var low = earliest.GetValueOrDefault(partition);
            var high = latest.GetValueOrDefault(partition);
            return new KafkaTopicPartitionBacklog
            {
                Partition = partition.Partition.Value,
                EarliestOffset = low.Value,
                LatestOffset = high.Value,
                ErrorCode = low.Error ?? high.Error ?? (low.Value is null || high.Value is null
                    ? "OffsetUnavailable" : low.Value > high.Value ? "InconsistentWatermarks" : null)
            };
        });
    }

    internal readonly record struct SampledOffset(long? Value, string? Error = null)
    {
        internal static SampledOffset From(TopicPartitionOffsetError item) => item.Error.IsError
            ? new(null, item.Error.Code.ToString()) : new(item.Offset.Value >= 0 ? item.Offset.Value : null);
    }

    private async Task<Dictionary<TopicPartition, SampledOffset>> ReadOffsetsInBatchesAsync(
        IAdminClient admin, IReadOnlyList<TopicPartition> partitions, OffsetSpec offsetSpec,
        CancellationToken cancellationToken)
    {
        var offsets = new Dictionary<TopicPartition, SampledOffset>(partitions.Count);
        foreach (var batch in partitions.Chunk(Math.Max(1, Option.OffsetQueryBatchSize)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var specs = batch.Select(partition => new TopicPartitionOffsetSpec
            {
                TopicPartition = partition,
                OffsetSpec = offsetSpec
            });
            await ReadOffsetBatchAsync(
                admin.ListOffsetsAsync(specs, new ListOffsetsOptions { RequestTimeout = Option.AdminRequestTimeout }),
                batch, offsets, cancellationToken);
        }
        return offsets;
    }

    internal static async Task ReadOffsetBatchAsync(Task<ListOffsetsResult> request, IReadOnlyList<TopicPartition> batch,
        Dictionary<TopicPartition, SampledOffset> offsets, CancellationToken cancellationToken)
    {
        IReadOnlyList<ListOffsetsResultInfo> results;
        try
        {
            results = (await KafkaNativeRequestAwaiter.AwaitAsync(request, cancellationToken)).ResultInfos;
        }
        catch (ListOffsetsException error)
        {
            // The native client includes the successful partitions in a partial failure.
            cancellationToken.ThrowIfCancellationRequested();
            results = error.Result.ResultInfos;
        }
        catch (KafkaException error) when (!error.Error.IsFatal)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var partition in batch) offsets[partition] = new(null, error.Error.Code.ToString());
            return;
        }

        foreach (var info in results)
        {
            var item = info.TopicPartitionOffsetError;
            offsets[item.TopicPartition] = SampledOffset.From(item);
        }
    }
}
