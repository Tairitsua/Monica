using System.Collections.Concurrent;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services.Support;
using Monica.Kafka;

namespace Monica.EventBus.Kafka.Services;

/// <summary>Retains the latest sample and the last complete rate baseline for each observed cluster. No connection credentials are stored.</summary>
public sealed class KafkaPerformanceCache
{
    private readonly ConcurrentDictionary<string, SampleSlot> _slots = new(StringComparer.Ordinal);

    internal SampleSlot For(KafkaClusterConfig cluster)
    {
        var target = SampleTarget.For(cluster);
        return _slots.AddOrUpdate(cluster.ClusterId, _ => new SampleSlot(target),
            (_, previous) => previous.Target == target ? previous : new SampleSlot(target));
    }

    internal void Forget(string id) => _slots.TryRemove(id, out _);

    internal readonly record struct SampleTarget(string BootstrapServers, string? SecurityProtocol, bool External,
        DateTimeOffset BoundAt)
    {
        internal static SampleTarget For(KafkaClusterConfig cluster) =>
            new(cluster.BootstrapServers, cluster.SecurityProtocol, cluster.CredentialsManagedExternally, cluster.UpdatedAt);
    }

    internal sealed class SampleSlot(SampleTarget target)
    {
        private readonly Lock _lock = new();
        private KafkaPerformanceSnapshot? _latest;
        private KafkaPerformanceSnapshot? _lastComplete;
        internal SampleTarget Target { get; } = target;

        internal KafkaPerformanceSnapshot? Read()
        {
            KafkaPerformanceSnapshot? latest;
            lock (_lock) latest = _latest;
            return latest is null ? null : CloneSnapshot(latest);
        }

        internal void Record(KafkaPerformanceSnapshot snapshot)
        {
            // Published copies never escape the slot. Compare and clone outside the lock.
            KafkaPerformanceSnapshot? baseline;
            lock (_lock) baseline = _lastComplete ?? _latest;
            KafkaPerformanceRateCalculator.ApplyRates(snapshot, baseline);
            var copy = CloneSnapshot(snapshot);
            lock (_lock)
            {
                if (_latest is not null && copy.CapturedAt <= _latest.CapturedAt) return;
                _latest = copy;
                if (copy.TotalLogEndOffset.HasValue && copy.TotalConsumerCommittedOffset.HasValue)
                    _lastComplete = copy;
            }
        }
    }

    private static KafkaPerformanceSnapshot CloneSnapshot(KafkaPerformanceSnapshot snapshot)
    {
        return new KafkaPerformanceSnapshot
        {
            ClusterId = snapshot.ClusterId,
            CapturedAt = snapshot.CapturedAt,
            HasMetadataSnapshot = snapshot.HasMetadataSnapshot,
            BrokerCount = snapshot.BrokerCount,
            TopicCount = snapshot.TopicCount,
            ConsumerGroupCount = snapshot.ConsumerGroupCount,
            TotalLag = snapshot.TotalLag,
            TotalLogEndOffset = snapshot.TotalLogEndOffset,
            TotalRetainedMessageCount = snapshot.TotalRetainedMessageCount,
            TotalConsumerCommittedOffset = snapshot.TotalConsumerCommittedOffset,
            MessageWriteRatePerSecond = snapshot.MessageWriteRatePerSecond,
            MessageConsumeRatePerSecond = snapshot.MessageConsumeRatePerSecond,
            IncludesJmxMetrics = snapshot.IncludesJmxMetrics,
            Message = snapshot.Message,
            TopicMetrics = snapshot.TopicMetrics
                .Select(metric => new KafkaTopicPerformanceSnapshot
                {
                    TopicName = metric.TopicName,
                    TotalLogEndOffset = metric.TotalLogEndOffset,
                    TotalRetainedMessageCount = metric.TotalRetainedMessageCount,
                    TotalConsumerCommittedOffset = metric.TotalConsumerCommittedOffset,
                    TotalLag = metric.TotalLag,
                    MessageWriteRatePerSecond = metric.MessageWriteRatePerSecond,
                    MessageConsumeRatePerSecond = metric.MessageConsumeRatePerSecond
                })
                .ToList(),
            ConsumerGroupMetrics = snapshot.ConsumerGroupMetrics
                .Select(CloneConsumerGroupMetric)
                .ToList()
        };
    }

    private static KafkaConsumerGroupTopicMetrics CloneConsumerGroupMetric(KafkaConsumerGroupTopicMetrics metric)
    {
        return new KafkaConsumerGroupTopicMetrics
        {
            TopicName = metric.TopicName,
            GroupId = metric.GroupId,
            State = metric.State,
            CapturedAt = metric.CapturedAt,
            TotalCurrentOffset = metric.TotalCurrentOffset,
            TotalLogEndOffset = metric.TotalLogEndOffset,
            TotalRetainedMessageCount = metric.TotalRetainedMessageCount,
            TotalLag = metric.TotalLag,
            ConsumeRatePerSecond = metric.ConsumeRatePerSecond,
            WriteRatePerSecond = metric.WriteRatePerSecond,
            Members = metric.Members
                .Select(member => new KafkaConsumerMemberMetrics
                {
                    ConsumerId = member.ConsumerId,
                    Host = member.Host,
                    ClientId = member.ClientId,
                    ConsumeRatePerSecond = member.ConsumeRatePerSecond,
                    Partitions = member.Partitions
                        .Select(partition => new KafkaConsumerPartitionMetrics
                        {
                            Partition = partition.Partition,
                            EarliestOffset = partition.EarliestOffset,
                            ErrorCode = partition.ErrorCode,
                            CurrentOffset = partition.CurrentOffset,
                            LogEndOffset = partition.LogEndOffset,
                            Lag = partition.Lag,
                            ConsumeRatePerSecond = partition.ConsumeRatePerSecond,
                            WriteRatePerSecond = partition.WriteRatePerSecond
                        })
                        .ToList()
                })
                .ToList()
        };
    }
}
