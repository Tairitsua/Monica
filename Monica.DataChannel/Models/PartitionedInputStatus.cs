namespace Monica.DataChannel.Models;

/// <summary>Read-only delivery policy and progress exposed by a partitioned input to observers.</summary>
/// <remarks>Progress is absent until the consumer starts. Endpoints own application of the policy.</remarks>
public sealed record PartitionedInputStatus(InputFailureDisposition Disposition, int MaxAttempts,
    string? DeadLetterTopic, InputDeliveryProgress? Progress);

/// <summary>Observable outcome when a partitioned input exhausts processing attempts.</summary>
public enum InputFailureDisposition { Block, LogAndSkip, DeadLetter }

/// <summary>Detached counts and blocked positions at the time of capture.</summary>
public sealed record InputDeliveryProgress(long ProcessedMessages, long SkippedMessages, long DeadLetteredMessages,
    IReadOnlyList<BlockedInputPartition> BlockedPartitions);

/// <summary>First outstanding record and the reason delivery stopped on its partition.</summary>
public sealed record BlockedInputPartition(string Topic, int Partition, long Offset, string Reason);
