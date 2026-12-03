namespace Monica.DataChannel.Models;

/// <summary>Read-only delivery policy and progress exposed by a partitioned input to observers.</summary>
/// <remarks>Progress is absent until the consumer starts. Endpoints own application of the policy.</remarks>
public sealed record PartitionedInputStatus(InputFailureDisposition Disposition, int MaxAttempts,
    string? DeadLetterTopic, InputDeliveryProgress? Progress)
{
    /// <summary>Configured bounds and commit policy, available before a consumer starts.</summary>
    public InputDeliveryLimits? Limits { get; init; }
}

/// <summary>Application buffer, explicit checkpoint and native fetch limits for a partitioned consumer.</summary>
public sealed record InputDeliveryLimits(int MaxConcurrentPartitions, int MaxBufferedMessages, long MaxBufferedBytes,
    int MaxUncommittedMessages, int CommitBatchSize, TimeSpan CommitInterval, int ConsumerFetchMaxBytes, int? ConsumerReceiveMessageMaxBytes);

/// <summary>Safe operator identity of an endpoint. The optional cluster ID names a configured management entry.</summary>
public sealed record EndpointTransportInfo(string Name, string? ClusterId, string? Topic, string? ConsumerGroupId, string? Partitioner);

/// <summary>Observable outcome when a partitioned input exhausts processing attempts.</summary>
public enum InputFailureDisposition { Block, LogAndSkip, DeadLetter }

/// <summary>Detached counts and blocked positions at the time of capture.</summary>
public sealed record InputDeliveryProgress(long ProcessedMessages, long SkippedMessages, long DeadLetteredMessages,
    IReadOnlyList<BlockedInputPartition> BlockedPartitions)
{
    /// <summary>Provider-reported consumer state at capture time.</summary>
    public string State { get; init; } = string.Empty;
    /// <summary>Partitions owned by this consumer member.</summary>
    public int AssignedPartitions { get; init; }
    /// <summary>All partitions paused by the consumer owner.</summary>
    public int PausedPartitions { get; init; }
    /// <summary>Owned partitions paused specifically for application buffer pressure.</summary>
    public int BackpressurePausedPartitions { get; init; }
    /// <summary>Workers currently executing a delivery.</summary>
    public int ActiveWorkers { get; init; }
    /// <summary>Application-buffered records, including active work.</summary>
    public int BufferedMessages { get; init; }
    /// <summary>Application-buffered payload, key and header bytes including active and retiring work.</summary>
    public long BufferedBytes { get; init; }
    /// <summary>Total records admitted since the consumer engine started.</summary>
    public long ReceivedMessages { get; init; }
    /// <summary>Deliberately filtered messages acknowledged by the broker.</summary>
    public long FilteredMessages { get; init; }
    /// <summary>Deliveries or terminal dispositions confirmed by the broker.</summary>
    public long CommittedMessages { get; init; }
    /// <summary>Completed records awaiting broker confirmation within the current assignment.</summary>
    public int UncommittedMessages { get; init; }
    /// <summary>Latest error code for an owned checkpoint still awaiting retry, or null after recovery.</summary>
    public string? LastCommitError { get; init; }
}

/// <summary>First outstanding record and the reason delivery stopped on its partition.</summary>
public sealed record BlockedInputPartition(string Topic, int Partition, long Offset, string Reason);
