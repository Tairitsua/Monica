using Confluent.Kafka;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services.Support;

namespace Monica.EventBus.Kafka.Providers.ConfluentKafka;

internal sealed partial class ConfluentKafkaOffsetMetricsProvider
{
    /// <summary>
    /// Captures member assignments and partition-level offsets for the supplied consumer groups.
    /// </summary>
    public async Task<KafkaConsumerMetricsSnapshot> CaptureConsumerMetricsAsync(
        KafkaClusterConfig cluster,
        IReadOnlyList<KafkaTopicSummary> topics,
        IReadOnlyList<KafkaConsumerGroupDescription> consumerGroups,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentNullException.ThrowIfNull(consumerGroups);
        cancellationToken.ThrowIfCancellationRequested();

        var applicationTopics = topics
            .Where(topic => !topic.IsInternal)
            .OrderBy(topic => topic.TopicName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var allPartitions = BuildTopicPartitions(applicationTopics);
        var partitionsByTopic = allPartitions.ToLookup(partition => partition.Topic, StringComparer.Ordinal);
        var capturedAt = DateTimeOffset.UtcNow;
        Dictionary<TopicPartition, KafkaTopicPartitionBacklog> watermarks;
        if (allPartitions.Count == 0)
        {
            watermarks = [];
        }
        else
        {
            using var admin = CreateAdminClient(cluster);
            watermarks = await ReadWatermarksAsync(admin, allPartitions, cancellationToken);
        }

        var metrics = new List<KafkaConsumerGroupTopicMetrics>();
        var groups = consumerGroups
            .Where(group => !string.IsNullOrWhiteSpace(group.GroupId))
            .Take(Math.Max(0, Option.MaxConsumerGroupsToInspect))
            .ToList();
        IReadOnlyList<GroupOffsetCapture> groupOffsetCaptures;
        if (groups.Count == 0 || allPartitions.Count == 0)
        {
            groupOffsetCaptures = [];
        }
        else
        {
            // Use isolated read-only consumers and bound the number of native handles.
            var parallelism = Math.Clamp(Option.ConsumerOffsetQueryParallelism, 1, groups.Count);
            using var gate = new SemaphoreSlim(parallelism, parallelism);
            var groupTasks = groups.Select(async group =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var offsets = await KafkaNativeRequestAwaiter.RunBlockingAsync(
                        () => ReadConsumerGroupPartitionOffsets(
                            cluster,
                            group.GroupId.Trim(),
                            allPartitions,
                            cancellationToken),
                        cancellationToken);
                    return new GroupOffsetCapture(offsets, null);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    group.ErrorMessage = string.IsNullOrWhiteSpace(group.ErrorMessage)
                        ? ex.Message
                        : $"{group.ErrorMessage}; {ex.Message}";
                    return new GroupOffsetCapture(
                        new Dictionary<TopicPartition, SampledOffset>(),
                        ex.Message);
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();
            groupOffsetCaptures = await Task.WhenAll(groupTasks);
        }

        var failedTopics = groupOffsetCaptures.SelectMany(capture => capture.Offsets)
            .Where(pair => pair.Value.Error is not null).Select(pair => pair.Key.Topic)
            .ToHashSet(StringComparer.Ordinal);
        for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var group = groups[groupIndex];
            var offsets = groupOffsetCaptures.Count > groupIndex
                ? groupOffsetCaptures[groupIndex].Offsets
                : new Dictionary<TopicPartition, SampledOffset>();
            foreach (var topicPartitions in partitionsByTopic)
            {
                var topicName = topicPartitions.Key;
                var hasAssignment = group.Members.Any(member => member.Partitions.Any(assignment =>
                    string.Equals(assignment.TopicName, topicName, StringComparison.Ordinal)));
                var hasCommittedOffset = topicPartitions.Any(partition => offsets.GetValueOrDefault(partition).Value.HasValue);
                if (!hasAssignment && !hasCommittedOffset)
                {
                    continue;
                }

                var partitionMetrics = topicPartitions
                    .Select(partition => CreatePartitionMetrics(watermarks[partition], offsets.GetValueOrDefault(partition)))
                    .ToList();
                var members = BuildMemberMetrics(group, topicName, partitionMetrics);

                metrics.Add(new KafkaConsumerGroupTopicMetrics
                {
                    TopicName = topicName,
                    GroupId = group.GroupId,
                    State = group.State,
                    CapturedAt = capturedAt,
                    TotalCurrentOffset = SumOffsets(partitionMetrics.Select(partition => partition.CurrentOffset)),
                    TotalLogEndOffset = SumOffsets(partitionMetrics.Select(partition => partition.LogEndOffset)),
                    TotalRetainedMessageCount = SumOffsets(topicPartitions.Select(partition => watermarks[partition].RetainedMessageCount)),
                    TotalLag = SumOffsets(partitionMetrics.Select(partition => partition.Lag)),
                    Members = members
                });
            }
        }

        var offsetDiagnostics = groupOffsetCaptures
            .Select((capture, index) => new { Capture = capture, Group = groups[index] })
            .Where(item => !string.IsNullOrWhiteSpace(item.Capture.ErrorMessage))
            .Select(item => $"{item.Group.GroupId}: {item.Capture.ErrorMessage}")
            .ToList();
        return new KafkaConsumerMetricsSnapshot
        {
            ClusterId = cluster.ClusterId,
            CapturedAt = capturedAt,
            Message = offsetDiagnostics.Count == 0 ? null : string.Join("; ", offsetDiagnostics),
            ConsumerGroups = groups,
            GroupMetrics = metrics
                .OrderBy(metric => metric.TopicName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(metric => metric.GroupId, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            PerformanceOffsetTotals = CreatePerformanceOffsetTotals(
                applicationTopics,
                watermarks,
                metrics,
                groupOffsetCaptures.All(capture => string.IsNullOrWhiteSpace(capture.ErrorMessage)),
                failedTopics)
        };
    }

    private Dictionary<TopicPartition, SampledOffset> ReadConsumerGroupPartitionOffsets(
        KafkaClusterConfig cluster,
        string groupId,
        IReadOnlyList<TopicPartition> partitions,
        CancellationToken cancellationToken)
    {
        using var consumer = CreateOffsetQueryConsumer(cluster, groupId);
        var offsets = new Dictionary<TopicPartition, SampledOffset>(partitions.Count);
        var batchSize = Math.Max(1, Option.OffsetQueryBatchSize);
        foreach (var batch in partitions.Chunk(batchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var item in consumer.Committed(batch, Option.AdminRequestTimeout))
                {
                    offsets[item.TopicPartition] = new SampledOffset(item.Offset.Value >= 0 ? item.Offset.Value : null);
                }
            }
            catch (TopicPartitionOffsetException ex)
            {
                foreach (var item in ex.Results)
                    offsets[item.TopicPartition] = SampledOffset.From(item);
            }

            // Do not dispose a native consumer while a blocking query is still running.
            cancellationToken.ThrowIfCancellationRequested();
        }

        return offsets;
    }

    internal static KafkaConsumerPartitionMetrics CreatePartitionMetrics(
        KafkaTopicPartitionBacklog watermark, SampledOffset committed)
    {
        var current = committed.Value;
        var end = watermark.LatestOffset;
        return new KafkaConsumerPartitionMetrics
        {
            Partition = watermark.Partition,
            CurrentOffset = current,
            EarliestOffset = watermark.EarliestOffset,
            LogEndOffset = end,
            ErrorCode = committed.Error ?? watermark.ErrorCode ?? (current > end ? "CommitAheadOfSample" : null),
            Lag = current <= end && watermark.EarliestOffset <= end ? end - current : null
        };
    }

    private static IReadOnlyList<KafkaConsumerMemberMetrics> BuildMemberMetrics(
        KafkaConsumerGroupDescription group,
        string topicName,
        IReadOnlyList<KafkaConsumerPartitionMetrics> partitionMetrics)
    {
        var byPartition = partitionMetrics.ToDictionary(partition => partition.Partition);
        var memberBuckets = group.Members
            .Select(member => new KafkaConsumerMemberMetrics
            {
                ConsumerId = member.ConsumerId,
                Host = member.Host,
                ClientId = member.ClientId,
                Partitions = member.Partitions
                    .Where(assignment => string.Equals(assignment.TopicName, topicName, StringComparison.Ordinal) &&
                                         byPartition.ContainsKey(assignment.Partition))
                    .Select(assignment => byPartition[assignment.Partition])
                    .OrderBy(partition => partition.Partition)
                    .ToList()
            })
            .Where(member => member.Partitions.Count > 0)
            .ToList();

        var assignedPartitions = memberBuckets
            .SelectMany(member => member.Partitions)
            .Select(partition => partition.Partition)
            .ToHashSet();
        var unassigned = partitionMetrics
            .Where(partition => !assignedPartitions.Contains(partition.Partition))
            .OrderBy(partition => partition.Partition)
            .ToList();
        if (unassigned.Count > 0)
        {
            memberBuckets.Add(new KafkaConsumerMemberMetrics
            {
                ConsumerId = string.Empty,
                Host = string.Empty,
                ClientId = string.Empty,
                Partitions = unassigned
            });
        }

        return memberBuckets
            .OrderBy(member => member.ConsumerId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static long? SumOffsets(IEnumerable<long?> values)
    {
        long? total = null;
        foreach (var value in values)
        {
            if (!value.HasValue) return null;
            total = checked(total.GetValueOrDefault() + value.Value);
        }
        return total;
    }

    private sealed record GroupOffsetCapture(
        Dictionary<TopicPartition, SampledOffset> Offsets,
        string? ErrorMessage);
}

