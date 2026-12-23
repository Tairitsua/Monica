namespace Monica.Kafka;

/// <summary>Size of a contiguous terminal prefix. Filtered counts deliberate drops within that prefix.</summary>
public readonly record struct KafkaDeliveryPrefix(int Count, int Filtered = 0);

/// <summary>One visibly blocked partition, which remains unacknowledged until endpoint reinitialization.</summary>
public sealed record KafkaBlockedPartition(string Topic, int Partition, long Offset, string Reason);

/// <summary>The effective consumer state, including partition and checkpoint failures.</summary>
public enum KafkaConsumerState
{
    /// <summary>Waiting for the group to confirm assignment.</summary>
    Starting,
    /// <summary>Group membership is established. A shared member can be idle with no partitions.</summary>
    Polling,
    /// <summary>The transport or an unconfirmed checkpoint requires recovery.</summary>
    Recovering,
    /// <summary>Delivery or dead-letter handoff will be retried.</summary>
    Retrying,
    /// <summary>A partition requires intervention. Other partitions can continue.</summary>
    Blocked,
    /// <summary>Polling ended normally.</summary>
    Stopped,
    /// <summary>Cleanup failed and the consumer cannot be replaced safely.</summary>
    Failed
}

/// <summary>A detached bounded-input snapshot; it contains no credentials or live clients.</summary>
public sealed record KafkaConsumerSnapshot(
    KafkaConsumerState State, int AssignedPartitions, int PausedPartitions, int BufferedMessages, int ActiveWorkers,
    long ReceivedMessages, long ProcessedMessages, long CommittedMessages, IReadOnlyList<KafkaBlockedPartition> BlockedPartitions)
{
    /// <summary>Gets whether this member can serve its group. Per-instance receivers also need an assigned partition.</summary>
    public bool IsAvailable => State == KafkaConsumerState.Polling;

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
