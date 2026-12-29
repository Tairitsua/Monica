namespace Monica.EventBus.Kafka.Models;

/// <summary>
/// Provider-neutral description of a Kafka consumer group and its live assignments.
/// </summary>
public sealed class KafkaConsumerGroupDescription
{
    /// <summary>
    /// Consumer group identifier.
    /// </summary>
    public string GroupId { get; set; } = string.Empty;

    /// <summary>
    /// Current state reported by Kafka.
    /// </summary>
    public string State { get; set; } = string.Empty;

    /// <summary>
    /// Provider diagnostic when the group description or metric query was incomplete; otherwise null.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Members currently registered in the group.
    /// </summary>
    public IReadOnlyList<KafkaConsumerGroupMemberAssignment> Members { get; set; } = [];
}

/// <summary>
/// Identity and partition assignment of one consumer-group member.
/// </summary>
public sealed class KafkaConsumerGroupMemberAssignment
{
    /// <summary>
    /// Broker-generated consumer identifier.
    /// </summary>
    public string ConsumerId { get; set; } = string.Empty;

    /// <summary>
    /// Host reported by the consumer.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Client identifier reported by the consumer.
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// Topic partitions assigned to this member at capture time.
    /// </summary>
    public IReadOnlyList<KafkaConsumerPartitionAssignment> Partitions { get; set; } = [];
}

/// <summary>
/// A single topic-partition assignment in a consumer group.
/// </summary>
public sealed class KafkaConsumerPartitionAssignment
{
    /// <summary>
    /// Topic name.
    /// </summary>
    public string TopicName { get; set; } = string.Empty;

    /// <summary>
    /// Partition number.
    /// </summary>
    public int Partition { get; set; }
}

/// <summary>
/// A captured consumer-group view for one topic.
/// </summary>
public sealed class KafkaConsumerGroupTopicMetrics
{
    /// <summary>
    /// Topic name.
    /// </summary>
    public string TopicName { get; set; } = string.Empty;

    /// <summary>
    /// Consumer group identifier.
    /// </summary>
    public string GroupId { get; set; } = string.Empty;

    /// <summary>
    /// Group state at capture time.
    /// </summary>
    public string State { get; set; } = string.Empty;

    /// <summary>
    /// UTC capture time.
    /// </summary>
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Sum of current offsets for the topic and group.
    /// </summary>
    public long? TotalCurrentOffset { get; set; }

    /// <summary>
    /// Sum of log-end offsets for the topic's partitions.
    /// </summary>
    public long? TotalLogEndOffset { get; set; }

    /// <summary>
    /// Total retained offset span, or null when any partition range is incomplete.
    /// </summary>
    public long? TotalRetainedMessageCount { get; set; }

    /// <summary>
    /// Sum of partition lag for the topic and group.
    /// </summary>
    public long? TotalLag { get; set; }

    /// <summary>
    /// Estimated consumer rate for this topic and group.
    /// </summary>
    public double? ConsumeRatePerSecond { get; set; }

    /// <summary>
    /// Estimated write rate for this topic.
    /// </summary>
    public double? WriteRatePerSecond { get; set; }

    /// <summary>
    /// Member-level metrics and partition assignments.
    /// </summary>
    public IReadOnlyList<KafkaConsumerMemberMetrics> Members { get; set; } = [];
}

/// <summary>
/// Captured metrics for one consumer-group member.
/// </summary>
public sealed class KafkaConsumerMemberMetrics
{
    /// <summary>
    /// Broker-generated consumer identifier. An empty value denotes an unassigned partition bucket.
    /// </summary>
    public string ConsumerId { get; set; } = string.Empty;

    /// <summary>
    /// Member host.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Member client identifier.
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// Estimated consumer rate for the partitions currently assigned to this member.
    /// </summary>
    /// <remarks>
    /// The value is <see langword="null"/> until a comparable previous capture exists, when the
    /// member has no assigned partitions, or when any assigned partition lacks a valid
    /// committed-offset baseline.
    /// </remarks>
    public double? ConsumeRatePerSecond { get; set; }

    /// <summary>
    /// Partition-level metrics assigned to this member.
    /// </summary>
    public IReadOnlyList<KafkaConsumerPartitionMetrics> Partitions { get; set; } = [];
}

/// <summary>
/// Offset and rate metrics for one partition from a consumer-group perspective.
/// </summary>
public sealed class KafkaConsumerPartitionMetrics
{
    /// <summary>
    /// Partition number.
    /// </summary>
    public int Partition { get; set; }

    /// <summary>First retained offset at sampling time, if known.</summary>
    public long? EarliestOffset { get; set; }

    /// <summary>Broker error or sampling issue. An uninitialized group alone is not an error.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>Offset span below the first retained offset. Gaps are not counts of lost records.</summary>
    public long? OffsetGap => EarliestOffset is { } start && CurrentOffset is { } current
        && (LogEndOffset is null || start <= LogEndOffset)
        ? Math.Max(0, start - current) : null;

    /// <summary>Part of the lag inside the sampled log range. Null for missing or incoherent offsets.</summary>
    public long? ReadableLag => Lag >= OffsetGap ? Lag - OffsetGap : null;

    /// <summary>
    /// Committed offset, or null when unset or unavailable.
    /// </summary>
    public long? CurrentOffset { get; set; }

    /// <summary>
    /// Log-end offset returned by Kafka.
    /// </summary>
    public long? LogEndOffset { get; set; }

    /// <summary>
    /// Full log-end minus committed offset span, including any gap. Null when unknown or ahead of the sampled end.
    /// </summary>
    public long? Lag { get; set; }

    /// <summary>
    /// Estimated consumer rate for this partition.
    /// </summary>
    public double? ConsumeRatePerSecond { get; set; }

    /// <summary>
    /// Estimated write rate for this partition.
    /// </summary>
    public double? WriteRatePerSecond { get; set; }
}

/// <summary>
/// Result of a detailed consumer metrics capture.
/// </summary>
public sealed class KafkaConsumerMetricsSnapshot
{
    /// <summary>
    /// Target cluster identifier.
    /// </summary>
    public string ClusterId { get; set; } = string.Empty;

    /// <summary>
    /// UTC capture time.
    /// </summary>
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Optional diagnostic message returned by the sampler.
    /// </summary>
    public string? Message { get; set; }

    /// <summary>
    /// Live consumer-group descriptions used for this capture.
    /// </summary>
    public IReadOnlyList<KafkaConsumerGroupDescription> ConsumerGroups { get; set; } = [];

    /// <summary>
    /// Topic/group metrics captured during this cycle.
    /// </summary>
    public IReadOnlyList<KafkaConsumerGroupTopicMetrics> GroupMetrics { get; set; } = [];

    /// <summary>
    /// Aggregate offset totals derived from the same broker queries, when supplied by the provider.
    /// </summary>
    public KafkaPerformanceOffsetTotals? PerformanceOffsetTotals { get; set; }
}
