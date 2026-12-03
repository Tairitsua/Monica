using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Monica.Kafka;

namespace Monica.DataChannel.Providers.Kafka;

/// <summary>Owns all native consumer calls. Workers execute the pipeline or publish a dead letter and report completion to the owner.</summary>
internal sealed class KafkaConsumerRuntime(
    KafkaOptions options,
    IKafkaDataChannelClientFactory clients,
    IProducer<byte[], byte[]>? deadLetterProducer,
    Func<ConsumeResult<byte[], byte[]>, CancellationToken, Task> deliver,
    Func<bool> isRoleQuarantined,
    Action<Exception, string> reportFailure,
    Action<bool> reportAvailability)
{
    private static readonly TimeSpan POLL_TIMEOUT = TimeSpan.FromMilliseconds(100);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _drainRequested;
    private readonly TaskCompletionSource _stopRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<TopicPartition, PartitionState> _partitions = [];
    private readonly List<Worker> _workers = [];
    private readonly List<PartitionState> _retiredStates = [];
    private readonly List<Exception> _cleanupFailures = [];
    private readonly HashSet<TopicPartition> _paused = [];
    private Task? _owner;
    private long _epoch;
    private long _workSequence;
    private long _received;
    private long _processed;
    private long _committed;
    private long _skipped;
    private long _deadLettered;
    private string _state = "Starting";
    private Error? _fatalError;
    private DateTimeOffset _nextNativeErrorReport;
    private KafkaConsumerSnapshot _snapshot = new("Starting", 0, 0, 0, 0, 0, 0, 0, []);

    internal KafkaConsumerSnapshot Snapshot => Volatile.Read(ref _snapshot);

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        _owner = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await _started.Task.WaitAsync(cancellationToken);
    }

    internal async Task StopAsync(CancellationToken? drainUntilHostStops = null)
    {
        if (drainUntilHostStops is { } token && _owner is not null)
        {
            _drainRequested = true;
            _stopRequested.TrySetResult();
            try { await _owner.WaitAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
        // No consumer is disposed while its owner is polling or while protected work still runs.
        try { await _lifetime.CancelAsync(); }
        finally
        {
            try
            {
                if (_owner is not null) await _owner;
                if (_cleanupFailures.Count > 0)
                    throw new AggregateException("Kafka consumer cleanup failed.", _cleanupFailures);
            }
            finally { _lifetime.Dispose(); }
        }
    }

    private void Run()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested && !_drainRequested)
            {
                IConsumer<byte[], byte[]>? consumer = null;
                try
                {
                    _fatalError = null;
                    var callbacks = new KafkaConsumerCallbacks(Assign, Retire, Retire) { Error = OnNativeError };
                    consumer = clients.CreateConsumer(KafkaClientConfiguration.Consumer(options), callbacks);
                    consumer.Subscribe(options.Topic!);
                    _state = "Polling";
                    _started.TrySetResult();
                    Poll(consumer);
                }
                catch (Exception exception)
                {
                    if (!_started.Task.IsCompleted)
                    {
                        _started.TrySetException(exception);
                        return;
                    }
                    if (!_lifetime.IsCancellationRequested)
                    {
                        _state = "Recovering";
                        reportFailure(exception, "Kafka input failed; restarting from committed offsets after owned work drains.");
                    }
                }
                finally
                {
                    try
                    {
                        Retire(_partitions.Keys.ToArray());
                        DrainWorkers();
                    }
                    catch (Exception exception)
                    {
                        _cleanupFailures.Add(exception);
                        reportFailure(exception, "Kafka worker cleanup failed.");
                    }
                    finally
                    {
                        try
                        {
                            // Close enters the same librdkafka LeaveGroup path avoided by the native EventBus provider.
                            // Dispose uses NO_CONSUMER_CLOSE. Group reassignment therefore waits for session timeout.
                            consumer?.Dispose();
                        }
                        catch (Exception exception)
                        {
                            _cleanupFailures.Add(exception);
                            reportFailure(exception, "Kafka consumer disposal failed.");
                        }
                    }
                    _paused.Clear();
                    PublishSnapshot();
                }
                if (!_lifetime.IsCancellationRequested && !_drainRequested)
                    _lifetime.Token.WaitHandle.WaitOne(options.RetryDelay);
            }
        }
        finally
        {
            _state = "Stopped";
            _started.TrySetCanceled();
            PublishSnapshot();
        }
    }

    private void Poll(IConsumer<byte[], byte[]> consumer)
    {
        var nextErrorReport = DateTimeOffset.MinValue;
        var serviceInterval = TimeSpan.FromMilliseconds(Math.Clamp(options.ConsumerMaxPollInterval.TotalMilliseconds / 4, 1, 250));
        var lastPoll = Stopwatch.GetTimestamp();
        while (!_lifetime.IsCancellationRequested)
        {
            CompleteWorkers();
            ReleaseRetiredStates();
            CommitReadyHeads(consumer);
            if (_drainRequested && _workers.Count == 0 && !_partitions.Values.Any(state => state.ReadyToCommit)) return;
            StartWorkers();
            var buffered = BufferedCount();
            var bytes = BufferedBytes();
            var demand = !_drainRequested && !isRoleQuarantined() && ActiveWorkCount() < options.MaxConcurrentPartitions
                && buffered < options.MaxBufferedMessages && bytes < options.MaxBufferedBytes
                && (_partitions.Count == 0 || _partitions.Values.Any(state => state.Head is null && state.Blocked is null
                    && CanFit(state.DeferredBytes, buffered, bytes) && !IsRetiring(state.Partition)));

            var remaining = serviceInterval - Stopwatch.GetElapsedTime(lastPoll);
            if (!demand && remaining > TimeSpan.Zero)
            {
                PublishSnapshot();
                WaitForProgress(remaining);
                continue;
            }

            ApplyBackpressure(consumer, buffered, bytes, demand);
            PublishSnapshot();
            try
            {
                lastPoll = Stopwatch.GetTimestamp();
                var timeout = !demand ? TimeSpan.Zero : buffered == 0 ? POLL_TIMEOUT : TimeSpan.FromMilliseconds(5);
                var record = consumer.Consume(timeout);
                if (_fatalError is { } fatalError) throw new KafkaException(fatalError);
                if (record is not null && !record.IsPartitionEOF) Accept(consumer, record);
            }
            catch (ConsumeException exception) when (!exception.Error.IsFatal && !IsOwnershipLoss(exception))
            {
                // Continue polling so broker callbacks and other partitions remain live. Never acknowledge an error.
                _state = "Recovering";
                BlockConsumeFailure(consumer, exception);
                if (DateTimeOffset.UtcNow >= nextErrorReport)
                {
                    reportFailure(exception, "Kafka input polling failed; no offset was acknowledged.");
                    nextErrorReport = DateTimeOffset.UtcNow + options.RetryDelay;
                }
                _lifetime.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(10));
            }
        }
    }

    private void WaitForProgress(TimeSpan remaining)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var state in _partitions.Values)
        {
            if (state.RetryAt > now && state.RetryAt - now < remaining) remaining = state.RetryAt - now;
        }

        // Worker tasks themselves are the completion signals, including a completion just before this wait.
        var signals = _workers.Select(worker => (Task)worker.Task)
            .Concat(_retiredStates.Select(state => state.CancellationCompletion).Where(task => !task.IsCompleted))
            .ToList();
        if (!_drainRequested) signals.Add(_stopRequested.Task);
        var timeout = (int)Math.Ceiling(remaining.TotalMilliseconds);
        if (signals.Count == 0) _lifetime.Token.WaitHandle.WaitOne(timeout);
        else Task.WaitAny(signals.ToArray(), timeout, _lifetime.Token);
    }

    private void OnNativeError(Error error)
    {
        if (!error.IsError) return;
        _state = "Recovering";
        if (error.IsFatal) _fatalError = error;
        if (DateTimeOffset.UtcNow < _nextNativeErrorReport) return;
        _nextNativeErrorReport = DateTimeOffset.UtcNow + options.RetryDelay;
        reportFailure(new KafkaException(error), "Kafka reported a native transport error; input acknowledgment remains explicit.");
    }

    private void BlockConsumeFailure(IConsumer<byte[], byte[]> consumer, ConsumeException exception)
    {
        var record = exception.ConsumerRecord;
        if (record is null || string.IsNullOrEmpty(record.Topic) || !_partitions.ContainsKey(record.TopicPartition)) return;
        // A deserialization or offset-reset error can otherwise be followed by a later readable offset. Fence the
        // partition before continuing to poll; a corrected deployment must explicitly reinitialize this input.
        Retire([record.TopicPartition]);
        _partitions.Add(record.TopicPartition, new PartitionState(record.TopicPartition, ++_epoch)
        {
            Blocked = new(record.Topic, record.Partition.Value, record.Offset.Value, exception.Error.Code.ToString())
        });
        PausePartition(consumer, record.TopicPartition);
    }

    private void Assign(IReadOnlyList<TopicPartition> partitions)
    {
        foreach (var partition in partitions)
        {
            if (_partitions.ContainsKey(partition)) Retire([partition]);
            _partitions.Add(partition, new PartitionState(partition, ++_epoch));
            // Native assignment is applied after this callback; pause decisions run after Consume returns.
            _paused.Remove(partition);
        }
    }

    private void Retire(IReadOnlyList<TopicPartition> partitions)
    {
        foreach (var partition in partitions)
        {
            if (!_partitions.Remove(partition, out var state)) continue;
            _paused.Remove(partition);
            // Removing ownership fences completions before cancellation callbacks can run.
            try { state.CancellationCompletion = state.Cancellation.CancelAsync(); }
            catch (Exception exception) { reportFailure(exception, "Kafka partition cancellation callback failed."); }
            state.ClearRecords();
            _retiredStates.Add(state);
        }
    }

    private void Accept(IConsumer<byte[], byte[]> consumer, ConsumeResult<byte[], byte[]> record)
    {
        if (!_partitions.TryGetValue(record.TopicPartition, out var state)) return;
        var size = RecordBytes(record);
        var buffered = BufferedCount();
        if (_drainRequested || state.Blocked is not null || IsRetiring(state.Partition)
            || buffered >= options.MaxBufferedMessages || !CanFit(size, buffered, BufferedBytes()))
        {
            // A service poll may assign a partition or return a record larger than the available byte budget.
            state.DeferredBytes = size;
            consumer.Seek(record.TopicPartitionOffset);
            PausePartition(consumer, state.Partition);
            return;
        }
        state.DeferredBytes = 0;
        state.Enqueue(record, size);
        _received++;
    }

    private void StartWorkers()
    {
        if (_drainRequested || isRoleQuarantined() || ActiveWorkCount() >= options.MaxConcurrentPartitions) return;
        foreach (var state in _partitions.Values.OrderBy(state => state.LastStarted))
        {
            if (_lifetime.IsCancellationRequested) break;
            if (ActiveWorkCount() >= options.MaxConcurrentPartitions) break;
            var record = state.Head;
            if (record is null || state.IsRunning || state.ReadyToCommit || state.Blocked is not null
                || state.RetryAt > DateTimeOffset.UtcNow || _workers.Any(worker => worker.State.Partition == state.Partition)
                || _retiredStates.Any(retired => retired.Partition == state.Partition)) continue;
            var processingFailure = state.ProcessingFailure;
            if (processingFailure is null) state.Attempts++;
            state.IsRunning = true;
            state.LastStarted = ++_workSequence;
            var token = state.Cancellation.Token;
            var task = Task.Run(async () =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (processingFailure is null)
                        await deliver(record, token);
                    else
                        await KafkaDeliveryFailure.ForwardAsync(deadLetterProducer!, options.DeadLetterTopic!,
                            options.ConsumerGroupId!, record, processingFailure, token);
                    token.ThrowIfCancellationRequested();
                    return (Exception?)null;
                }
                catch (Exception exception) { return exception; }
            }, CancellationToken.None);
            _workers.Add(new Worker(state, task));
        }
    }

    private void CompleteWorkers()
    {
        for (var index = _workers.Count - 1; index >= 0; index--)
        {
            var worker = _workers[index];
            if (!worker.Task.IsCompleted) continue;
            _workers.RemoveAt(index);
            worker.State.IsRunning = false;
            var failure = worker.Task.GetAwaiter().GetResult();
            var state = worker.State;
            if (!IsCurrent(state) || state.Cancellation.IsCancellationRequested || _lifetime.IsCancellationRequested) continue;
            var record = state.Head!;
            if (failure is null)
            {
                state.ReadyToCommit = true;
                if (state.ProcessingFailure is null) _processed++;
                continue;
            }
            if (isRoleQuarantined())
            {
                // Quarantine can outlast a retry budget while another delivery drains. Keep the unadmitted offset for restart.
                state.Blocked = new(record.Topic, record.Partition.Value, record.Offset.Value, failure.GetType().Name);
                state.ClearRecords();
                continue;
            }
            if (state.ProcessingFailure is not null)
            {
                state.RetryAt = DateTimeOffset.UtcNow + options.RetryDelay;
                reportFailure(failure, $"Kafka dead-letter publication failed at {record.TopicPartitionOffset}; retrying the handoff without acknowledging.");
                continue;
            }
            if (state.Attempts < options.ProcessingMaxAttempts)
            {
                state.RetryAt = DateTimeOffset.UtcNow + options.RetryDelay;
                reportFailure(failure, $"Kafka processing failed at {record.TopicPartitionOffset}; retry {state.Attempts + 1} is pending without acknowledgment.");
                continue;
            }

            var identity = KafkaDeliveryFailure.Describe(record, failure);
            switch (options.ProcessingFailureAction)
            {
                case KafkaFailureAction.LogAndSkip:
                    reportFailure(failure, $"Kafka input is skipping {identity} after {state.Attempts} attempts.");
                    state.ProcessingFailure = failure;
                    state.ReadyToCommit = true;
                    break;
                case KafkaFailureAction.DeadLetter:
                    reportFailure(failure, $"Kafka input is forwarding {identity} to '{options.DeadLetterTopic}' after {state.Attempts} attempts.");
                    state.ProcessingFailure = failure;
                    break;
                default:
                    state.Blocked = new(record.Topic, record.Partition.Value, record.Offset.Value, failure.GetType().Name);
                    state.ClearRecords();
                    reportFailure(failure, $"Kafka partition {record.TopicPartition} is blocked at offset {record.Offset}; reinitialize after correcting the failure. {identity}");
                    break;
            }
        }
    }

    private void CommitReadyHeads(IConsumer<byte[], byte[]> consumer)
    {
        foreach (var state in _partitions.Values)
        {
            if (_lifetime.IsCancellationRequested) break;
            var record = state.Head;
            if (!state.ReadyToCommit || record is null || state.Cancellation.IsCancellationRequested
                || state.RetryAt > DateTimeOffset.UtcNow) continue;
            try
            {
                // Each earlier record in this partition already has a committed disposition.
                consumer.Commit([new TopicPartitionOffset(state.Partition, record.Offset + 1)]);
                if (state.ProcessingFailure is not null)
                {
                    if (options.ProcessingFailureAction == KafkaFailureAction.LogAndSkip) _skipped++;
                    else _deadLettered++;
                }
                state.ProcessingFailure = null;
                state.RemoveHead();
                state.ReadyToCommit = false;
                state.CommitFailed = false;
                state.Attempts = 0;
                state.RetryAt = DateTimeOffset.MinValue;
                _committed++;
                _state = "Polling";
            }
            catch (KafkaException exception) when (IsOwnershipLoss(exception) || exception.Error.IsFatal)
            {
                // Do not seek a lost partition or commit any later position with an unsafe generation.
                throw new InvalidOperationException("Kafka ownership changed before acknowledgment; recreate the consumer.", exception);
            }
            catch (Exception exception)
            {
                state.RetryAt = DateTimeOffset.UtcNow + options.RetryDelay;
                state.CommitFailed = true;
                _state = "Recovering";
                reportFailure(exception, $"Kafka acknowledgment failed at {record.TopicPartitionOffset}; retrying only the commit.");
            }
        }
    }

    private bool CanFit(long size, int buffered, long bytes) =>
        buffered == 0 || size <= options.MaxBufferedBytes - bytes;

    private bool IsRetiring(TopicPartition partition) => _retiredStates.Any(state => state.Partition == partition);

    private void ApplyBackpressure(IConsumer<byte[], byte[]> consumer, int buffered, long bytes, bool demand)
    {
        var shares = Math.Clamp(_partitions.Count, 1, options.MaxConcurrentPartitions);
        var countLimit = Math.Max(1, options.MaxBufferedMessages / shares);
        var byteLimit = Math.Max(1, options.MaxBufferedBytes / shares);
        foreach (var state in _partitions.Values)
        {
            // Keep native prefetch intact while waiting for work. Limit an occupied partition when
            // looking for work elsewhere, or when a mandatory service poll has exhausted headroom.
            if (state.BufferPaused)
                state.BufferPaused = state.Count > countLimit / 2 || state.Bytes > byteLimit / 2;
            else if (demand || buffered >= options.MaxBufferedMessages || bytes >= options.MaxBufferedBytes)
                state.BufferPaused = state.Count >= countLimit || state.Bytes >= byteLimit;

            var pause = state.BufferPaused || buffered >= options.MaxBufferedMessages || bytes >= options.MaxBufferedBytes
                || !CanFit(state.DeferredBytes, buffered, bytes) || _drainRequested || state.Blocked is not null
                || IsRetiring(state.Partition);
            if (pause) PausePartition(consumer, state.Partition);
            else if (_paused.Remove(state.Partition)) consumer.Resume([state.Partition]);
        }
    }

    private static long RecordBytes(ConsumeResult<byte[], byte[]> record)
    {
        var message = record.Message;
        long bytes = (long)(message.Key?.Length ?? 0) + (message.Value?.Length ?? 0);
        if (message.Headers is not null)
            foreach (var header in message.Headers)
                bytes += (long)Encoding.UTF8.GetByteCount(header.Key) + (header.GetValueBytes()?.Length ?? 0);
        return bytes;
    }

    private void PausePartition(IConsumer<byte[], byte[]> consumer, TopicPartition partition)
    {
        if (_paused.Add(partition)) consumer.Pause([partition]);
    }

    private bool IsCurrent(PartitionState state) => _partitions.TryGetValue(state.Partition, out var current)
        && current.Epoch == state.Epoch && ReferenceEquals(current, state);

    private int BufferedCount() => _partitions.Values.Sum(state => state.Count)
        + _retiredStates.Count(state => state.IsRunning || !state.CancellationCompletion.IsCompleted);

    private long BufferedBytes() => _partitions.Values.Sum(state => state.Bytes) + _retiredStates.Sum(state => state.Bytes);

    private int ActiveWorkCount() => _workers.Count
        + _retiredStates.Count(state => !state.IsRunning && !state.CancellationCompletion.IsCompleted);

    private void DrainWorkers()
    {
        foreach (var worker in _workers)
        {
            // Pipeline cancellation is cooperative. Never release the inner receiver or start its replacement early.
            worker.Task.GetAwaiter().GetResult();
            worker.State.IsRunning = false;
        }
        _workers.Clear();
        foreach (var state in _retiredStates)
        {
            ObserveCancellation(state);
            state.Cancellation.Dispose();
        }
        _retiredStates.Clear();
    }

    private void ReleaseRetiredStates()
    {
        for (var index = _retiredStates.Count - 1; index >= 0; index--)
        {
            var state = _retiredStates[index];
            if (state.IsRunning || !state.CancellationCompletion.IsCompleted) continue;
            ObserveCancellation(state);
            state.Cancellation.Dispose();
            _retiredStates.RemoveAt(index);
        }
    }

    private void ObserveCancellation(PartitionState state)
    {
        try { state.CancellationCompletion.GetAwaiter().GetResult(); }
        catch (Exception exception) { reportFailure(exception, "Kafka partition cancellation callback failed."); }
    }

    private void PublishSnapshot()
    {
        var blocked = _partitions.Values.Where(state => state.Blocked is not null).Select(state => state.Blocked!).ToArray();
        var stateName = blocked.Length > 0 ? "Blocked"
            : _partitions.Values.Any(state => state.CommitFailed) ? "Recovering"
            : _partitions.Values.Any(state => state.Head is not null && !state.ReadyToCommit && !state.IsRunning && state.Attempts > 0) ? "Retrying"
            : _state;
        Volatile.Write(ref _snapshot, new(stateName, _partitions.Count, _paused.Count, BufferedCount(), ActiveWorkCount(),
            _received, _processed, _committed, Array.AsReadOnly(blocked)) { SkippedMessages = _skipped, DeadLetteredMessages = _deadLettered });
        reportAvailability(stateName is "Recovering" or "Retrying" or "Blocked" or "Stopped");
    }

    private static bool IsOwnershipLoss(KafkaException exception) => IsOwnershipLoss(exception.Error.Code)
        || exception is TopicPartitionOffsetException offsetFailure && offsetFailure.Results.Any(item => IsOwnershipLoss(item.Error.Code));

    private static bool IsOwnershipLoss(ErrorCode code) => code is ErrorCode.Local_State or ErrorCode.Local_AssignmentLost
        or ErrorCode.Local_MaxPollExceeded or ErrorCode.IllegalGeneration or ErrorCode.UnknownMemberId or ErrorCode.RebalanceInProgress;

    private sealed class PartitionState(TopicPartition partition, long epoch)
    {
        internal TopicPartition Partition { get; } = partition;
        internal long Epoch { get; } = epoch;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Task CancellationCompletion { get; set; } = Task.CompletedTask;
        private readonly Queue<(ConsumeResult<byte[], byte[]> Record, long Size)> _records = new();
        internal ConsumeResult<byte[], byte[]>? Head => _records.TryPeek(out var head) ? head.Record : null;
        internal int Count => _records.Count;
        internal long Bytes { get; private set; }
        internal long DeferredBytes { get; set; }
        internal bool BufferPaused { get; set; }

        internal void Enqueue(ConsumeResult<byte[], byte[]> record, long size)
        {
            _records.Enqueue((record, size));
            Bytes += size;
        }

        internal void RemoveHead() => Bytes -= _records.Dequeue().Size;

        internal void ClearRecords()
        {
            Bytes = IsRunning && _records.TryPeek(out var head) ? head.Size : 0;
            _records.Clear();
        }

        internal long LastStarted { get; set; }
        internal KafkaBlockedPartition? Blocked { get; set; }
        internal Exception? ProcessingFailure { get; set; }
        internal bool IsRunning { get; set; }
        internal bool ReadyToCommit { get; set; }
        internal bool CommitFailed { get; set; }
        internal int Attempts { get; set; }
        internal DateTimeOffset RetryAt { get; set; }
    }

    private sealed record Worker(PartitionState State, Task<Exception?> Task);
}
