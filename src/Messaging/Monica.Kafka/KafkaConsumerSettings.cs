namespace Monica.Kafka;

/// <summary>Immutable delivery limits for one manually committed Kafka group member.</summary>
public sealed record KafkaConsumerSettings(string Topic, string ConsumerGroupId)
{
    /// <summary>Gets or sets the maximum concurrent partition operations. Defaults to four.</summary>
    public int MaxConcurrentPartitions { get; init; } = 4;
    /// <summary>Gets or sets the application-wide input buffer limit, including queued records and active/retired work. Defaults to 64.</summary>
    public int MaxBufferedMessages { get; init; } = 64;
    /// <summary>Maximum application-buffered bytes. A single larger record can run alone. Native prefetch and transient deserialization allocations are separate.</summary>
    public long MaxBufferedBytes { get; init; } = 64L * 1024 * 1024;
    /// <summary>Number of completed records that triggers a commit. One delivers a singleton and holds the next record in that partition until the broker confirms the previous offset.</summary>
    public int CommitBatchSize { get; init; } = 64;
    /// <summary>Gets or sets the target maximum age of a completed record before attempting a commit. Defaults to 250 ms.</summary>
    public TimeSpan CommitInterval { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>Gets or sets the maximum combined in-flight and completed but unconfirmed records. Defaults to 256.</summary>
    public int MaxUncommittedMessages { get; init; } = 256;
    /// <summary>Gets or sets the total processing attempts before applying the failure action. Defaults to three.</summary>
    public int ProcessingMaxAttempts { get; init; } = 3;
    /// <summary>Disposition after processing attempts are exhausted. Block retains the partition by default.</summary>
    public KafkaFailureAction ProcessingFailureAction { get; init; } = KafkaFailureAction.Block;
    /// <summary>Distinct topic on the same broker for a DeadLetter input. Provision its retention for replay.</summary>
    public string? DeadLetterTopic { get; init; }
    /// <summary>Gets or sets processing and commit retry spacing. Defaults to one second; polling continues.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Gets or sets the native maximum interval between polls. Defaults to five minutes.</summary>
    public TimeSpan ConsumerMaxPollInterval { get; init; } = TimeSpan.FromMinutes(5);
    internal void Validate(bool hasDeadLetterProducer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Topic);
        ArgumentException.ThrowIfNullOrWhiteSpace(ConsumerGroupId);
        KafkaDeliveryFailure.Validate(ProcessingFailureAction, Topic, DeadLetterTopic);
        if (ProcessingFailureAction == KafkaFailureAction.DeadLetter && !hasDeadLetterProducer)
            throw new ArgumentException("Dead-letter processing requires an owned producer.");
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxConcurrentPartitions, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxBufferedMessages, MaxConcurrentPartitions);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxBufferedBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(CommitBatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxUncommittedMessages, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(ProcessingMaxAttempts, 1);
        if (RetryDelay.TotalMilliseconds is < 0 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(RetryDelay));
        if (CommitInterval.TotalMilliseconds is < 1 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(CommitInterval));
        if (ConsumerMaxPollInterval.TotalMilliseconds is < 1 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(ConsumerMaxPollInterval));
        if (Batch is { } batch && (batch.MaxMessages < 1 || batch.MaxBytes < 1 || batch.MaxWait < TimeSpan.Zero))
            throw new ArgumentOutOfRangeException(nameof(Batch));
    }

    /// <summary>Optional collection window for partition batches. Unset delivers individual records.</summary>
    public KafkaBatchWindow? Batch { get; init; }
}

/// <summary>Maximum records, encoded bytes and elapsed collection time for one receive window. An oversized first record runs alone.</summary>
public sealed record KafkaBatchWindow(int MaxMessages, long MaxBytes, TimeSpan MaxWait);
