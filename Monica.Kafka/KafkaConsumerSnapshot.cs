namespace Monica.Kafka;

/// <summary>Size of a contiguous terminal prefix. Filtered counts deliberate drops within that prefix.</summary>
public readonly record struct KafkaDeliveryPrefix(int Count, int Filtered = 0);

/// <summary>One visibly blocked partition, which remains unacknowledged until endpoint reinitialization.</summary>
public sealed record KafkaBlockedPartition(string Topic, int Partition, long Offset, string Reason);

/// <summary>A detached bounded-input snapshot; it contains no credentials or live clients.</summary>
public sealed record KafkaConsumerSnapshot(
    string State, int AssignedPartitions, int PausedPartitions, int BufferedMessages, int ActiveWorkers,
    long ReceivedMessages, long ProcessedMessages, long CommittedMessages, IReadOnlyList<KafkaBlockedPartition> BlockedPartitions)
{
    /// <summary>Bytes retained in the application budget, including active and retired deliveries.</summary>
    public long BufferedBytes { get; init; }
    /// <summary>Owned partitions currently held for input-buffer pressure, excluding drain and failure fences.</summary>
    public int BackpressurePausedPartitions { get; init; }
    /// <summary>Latest outstanding commit error code within this assignment, cleared when confirmed or revoked.</summary>
    public string? LastCommitError { get; init; }
    /// <summary>Completed deliveries or terminal dispositions awaiting broker confirmation in owned partitions.</summary>
    public int UncommittedMessages { get; init; }
    /// <summary>Deliberately filtered records whose offset has been confirmed by the broker.</summary>
    public long FilteredMessages { get; init; }
    /// <summary>Failed records whose offset was committed under LogAndSkip.</summary>
    public long SkippedMessages { get; init; }
    /// <summary>Failed records durably forwarded before their source offset was committed.</summary>
    public long DeadLetteredMessages { get; init; }
}
