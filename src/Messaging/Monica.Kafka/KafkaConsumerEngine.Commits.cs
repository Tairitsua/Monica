using Confluent.Kafka;

namespace Monica.Kafka;

public sealed partial class KafkaConsumerEngine
{
    // A checkpoint belongs to one assignment epoch. Only the owner updates it, in delivered order.
    private sealed class OffsetCheckpoint
    {
        internal TopicPartitionOffset? Next { get; set; }
        internal int Count { get; set; }
        internal int Skipped { get; set; }
        internal int Filtered { get; set; }
        internal int DeadLettered { get; set; }
        internal long Due { get; set; }
        internal string? Error { get; set; }
        internal long FailureSequence { get; set; }
        internal bool Failed => Error is not null;
    }

    private void SettleHead(PartitionState state)
    {
        var record = state.Head!;
        var checkpoint = state.Checkpoint;
        if (checkpoint.Count == 0) checkpoint.Due = Environment.TickCount64 + (long)Math.Ceiling(options.CommitInterval.TotalMilliseconds);
        checkpoint.Next = new TopicPartitionOffset(record.TopicPartition, record.Offset + 1, record.LeaderEpoch);
        checkpoint.Count++;
        _uncommitted++;
        if (state.ProcessingFailure is not null)
        {
            if (options.ProcessingFailureAction == KafkaFailureAction.LogAndSkip) checkpoint.Skipped++;
            else checkpoint.DeadLettered++;
        }
        state.RemoveHead();
        state.RemainingDelivery--;
        state.ProcessingFailure = null;
        state.Attempts = 0;
        state.RetryAt = DateTimeOffset.MinValue;
    }

    private TimeSpan LimitByCommitDeadline(TimeSpan timeout)
    {
        if (_uncommitted == 0) return timeout;
        var now = Environment.TickCount64;
        foreach (var state in _partitions.Values)
        {
            var checkpoint = state.Checkpoint;
            if (checkpoint.Count == 0) continue;
            var remaining = TimeSpan.FromMilliseconds(checkpoint.Due - now);
            if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;
            if (remaining < timeout) timeout = remaining;
        }
        return timeout;
    }

    private void Revoke(IConsumer<byte[], byte[]>? consumer, IReadOnlyList<TopicPartition> partitions)
    {
        // Close admission before a final commit or the next assignment's position lookup can block.
        _state = KafkaConsumerState.Starting;
        _checkCoordinatorAt = null;
        PublishSnapshot();
        try
        {
            if (consumer is null) return;
            CompleteWorkers();
            FlushOffsets(consumer, force: true, finalAttempt: true, partitions: partitions);
        }
        finally
        {
            Retire(partitions);
            _state = KafkaConsumerState.Starting;
        }
    }

    private void FlushOffsets(IConsumer<byte[], byte[]> consumer, bool force, bool finalAttempt = false,
        IReadOnlyList<TopicPartition>? partitions = null)
    {
        var now = Environment.TickCount64;
        var count = _uncommitted;
        if (count == 0) return;
        if (!force && count < Math.Min(options.CommitBatchSize, options.MaxUncommittedMessages)
            && !_partitions.Values.Any(s => s.Checkpoint.Count > 0 && s.Checkpoint.Due <= now)) return;

        var batch = _partitions.Values.Where(s => s.Checkpoint.Count > 0 && (partitions is null || partitions.Contains(s.Partition))
            && (finalAttempt || !s.Checkpoint.Failed || s.Checkpoint.Due <= now)).ToArray();
        if (batch.Length == 0) return;
        try
        {
            consumer.Commit(batch.Select(s => s.Checkpoint.Next!).ToArray());
            foreach (var state in batch) Confirm(state.Checkpoint);
        }
        catch (TopicPartitionOffsetException exception)
        {
            var results = exception.Results.ToDictionary(result => result.TopicPartition);
            foreach (var state in batch)
            {
                if (results.TryGetValue(state.Partition, out var result) && !result.Error.IsError && result.Offset == state.Checkpoint.Next!.Offset)
                    Confirm(state.Checkpoint);
                else DeferCommit(state.Checkpoint, result?.Error.IsError == true ? result.Error.Code.ToString() : "UnconfirmedOffset");
            }
            if (IsOwnershipLoss(exception) || exception.Error.IsFatal || exception.Results.Any(r => r.Error.IsFatal)) throw;
            reportFailure(exception, "Kafka returned a partial offset commit; unconfirmed partitions will replay or retry.");
        }
        catch (KafkaException exception) when (IsOwnershipLoss(exception) || exception.Error.IsFatal) { throw; }
        catch (Exception exception)
        {
            var code = exception is KafkaException failure ? failure.Error.Code.ToString() : exception.GetType().Name;
            foreach (var state in batch) DeferCommit(state.Checkpoint, code);
            reportFailure(exception, "Kafka offset commit failed; unconfirmed offsets will replay or retry.");
        }
    }

    private void Confirm(OffsetCheckpoint checkpoint)
    {
        MarkPolling();
        _uncommitted -= checkpoint.Count;
        _committed += checkpoint.Count;
        var processed = checkpoint.Count - checkpoint.Skipped - checkpoint.DeadLettered - checkpoint.Filtered;
        _filtered += checkpoint.Filtered;
        _skipped += checkpoint.Skipped;
        _deadLettered += checkpoint.DeadLettered;
        checkpoint.Count = checkpoint.Skipped = checkpoint.DeadLettered = checkpoint.Filtered = 0;
        checkpoint.Next = null;
        checkpoint.Error = null;
        reportConfirmed?.Invoke(processed);
    }

    private void DeferCommit(OffsetCheckpoint checkpoint, string code)
    {
        checkpoint.Error = code;
        checkpoint.FailureSequence = ++_commitFailureSequence;
        checkpoint.Due = Environment.TickCount64 + (long)Math.Ceiling(options.RetryDelay.TotalMilliseconds);
    }
}
