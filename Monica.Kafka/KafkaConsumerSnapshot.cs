namespace Monica.Kafka;

/// <summary>One visibly blocked partition, which remains unacknowledged until endpoint reinitialization.</summary>
public sealed record KafkaBlockedPartition(string Topic, int Partition, long Offset, string Reason);

/// <summary>A detached bounded-input snapshot; it contains no credentials or live clients.</summary>
public sealed record KafkaConsumerSnapshot(
    string State, int AssignedPartitions, int PausedPartitions, int BufferedMessages, int ActiveWorkers,
    long ReceivedMessages, long ProcessedMessages, long CommittedMessages, IReadOnlyList<KafkaBlockedPartition> BlockedPartitions)
{
    /// <summary>Completed deliveries or terminal dispositions awaiting broker confirmation in owned partitions.</summary>
    public int UncommittedMessages { get; init; }
    /// <summary>Failed records whose offset was committed under LogAndSkip.</summary>
    public long SkippedMessages { get; init; }
    /// <summary>Failed records durably forwarded before their source offset was committed.</summary>
    public long DeadLetteredMessages { get; init; }
}
