using System.Diagnostics;
using System.Text;
using Confluent.Kafka;

namespace Monica.Kafka;

/// <summary>Owns all native consumer calls. Workers execute the pipeline or publish a dead letter and report completion to the owner.</summary>
/// <remarks>Create one engine per subscription. Start once, then stop once. The factory must create a fresh consumer with automatic commit and offset storage disabled.
/// The delivery delegate returns the length of the successfully handled prefix of its partition batch. A thrown processing error identifies the first outstanding record.
/// The engine owns the consumer and borrows the optional dead-letter producer until shutdown completes.
/// When the receiver already logs processing failures, supply reportDisposition for retry and terminal decisions only.
/// Admission refusal keeps the offset for redelivery. Observer callbacks execute on the poll owner and must return promptly.
/// The observer receives the same detached snapshot as Snapshot. Subscription alone does not establish group membership.
/// After a transport error, a new assignment, an owned record or a confirmed commit proves progress.
/// After all brokers disconnect, an idle owner can also confirm coordinator contact with a bounded committed-offset read.
/// Empty polls provide no such evidence. Outstanding checkpoint failures remain visible independently.
/// Confirmation reports only successfully processed records acknowledged by the broker, excluding skipped and dead-lettered records.</remarks>
public sealed partial class KafkaConsumerEngine(
    KafkaConsumerSettings options,
    Func<KafkaConsumerCallbacks, IConsumer<byte[], byte[]>> createConsumer,
    IProducer<byte[], byte[]>? deadLetterProducer,
    Func<IReadOnlyList<ConsumeResult<byte[], byte[]>>, CancellationToken, Task<KafkaDeliveryPrefix>> deliver,
    Func<bool> isAdmissionClosed,
    Action<Exception, string> reportFailure,
    Action<KafkaConsumerSnapshot> reportSnapshot,
    Func<Exception, bool>? isAdmissionRefusal = null,
    Action<int>? reportConfirmed = null,
    Action<string>? reportDisposition = null)
{
    /// <summary>Creates an engine for a receiver that processes every record in its completed prefix.</summary>
    public KafkaConsumerEngine(KafkaConsumerSettings options,
        Func<KafkaConsumerCallbacks, IConsumer<byte[], byte[]>> createConsumer,
        IProducer<byte[], byte[]>? deadLetterProducer,
        Func<IReadOnlyList<ConsumeResult<byte[], byte[]>>, CancellationToken, Task<int>> deliver,
        Func<bool> isAdmissionClosed, Action<Exception, string> reportFailure, Action<KafkaConsumerSnapshot> reportSnapshot,
        Func<Exception, bool>? isAdmissionRefusal = null, Action<int>? reportConfirmed = null,
        Action<string>? reportDisposition = null)
        : this(options, createConsumer, deadLetterProducer,
            async (records, token) => new KafkaDeliveryPrefix(await deliver(records, token)),
            isAdmissionClosed, reportFailure, reportSnapshot, isAdmissionRefusal, reportConfirmed, reportDisposition) { }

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
    private readonly object _lifecycle = new();
    private Task? _owner;
    private Task? _stop;
    private long _epoch;
    private long _workSequence;
    private long _commitFailureSequence;
    private long _received;
    private long _processed;
    private long _filtered;
    private long _committed;
    private int _uncommitted;
    private long _skipped;
    private long _deadLettered;
    private KafkaConsumerState _state = KafkaConsumerState.Starting;
    private Error? _fatalError;
    private long? _checkCoordinatorAt;
    private DateTimeOffset _nextNativeErrorReport;
    private KafkaConsumerSnapshot _snapshot = new(KafkaConsumerState.Starting, 0, 0, 0, 0, 0, 0, 0, []);

    /// <summary>Last detached state published by the poll owner.</summary>
    public KafkaConsumerSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>Starts the native poll owner and waits until subscription succeeds.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            if (_owner is not null || _stop is not null) throw new InvalidOperationException("A Kafka engine can only start once.");
            options.Validate(deadLetterProducer is not null);
            cancellationToken.ThrowIfCancellationRequested();
            _owner = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        await _started.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Stops admission. A supplied token permits admitted work and offsets to drain until cancellation.</summary>
    public Task StopAsync(CancellationToken? drainUntilHostStops = null)
    {
        lock (_lifecycle) return _stop ??= StopCoreAsync(drainUntilHostStops);
    }

    private async Task StopCoreAsync(CancellationToken? drainUntilHostStops)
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
                    _checkCoordinatorAt = null;
                    var callbacks = new KafkaConsumerCallbacks(Assign, partitions => Revoke(consumer, partitions), Lost) { Error = OnNativeError };
                    consumer = createConsumer(callbacks);
                    consumer.Subscribe(options.Topic!);
                    PublishSnapshot();
                    _started.TrySetResult();
                    try { Poll(consumer); }
                    catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
                    // On orderly cancellation make one final attempt for already settled work before disposal.
                    FlushOffsets(consumer, force: true, finalAttempt: true);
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
                        _state = KafkaConsumerState.Recovering;
                        PublishSnapshot();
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
                    if (_cleanupFailures.Count > 0) _state = KafkaConsumerState.Failed;
                    PublishSnapshot();
                }
                if (_cleanupFailures.Count > 0) break;
                if (!_lifetime.IsCancellationRequested && !_drainRequested)
                    _lifetime.Token.WaitHandle.WaitOne(options.RetryDelay);
            }
        }
        finally
        {
            if (_cleanupFailures.Count == 0) _state = KafkaConsumerState.Stopped;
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
            FlushOffsets(consumer, force: _drainRequested || isAdmissionClosed());
            var pending = _uncommitted;
            if (_drainRequested && _workers.Count == 0 && pending == 0) return;
            StartWorkers(pending);
            var buffered = BufferedCount();
            var bytes = BufferedBytes();
            var demand = pending < options.MaxUncommittedMessages - ActiveRecords() && !_drainRequested && !isAdmissionClosed() && ActiveWorkCount() < options.MaxConcurrentPartitions
                && buffered < options.MaxBufferedMessages && bytes < options.MaxBufferedBytes
                && (_partitions.Count == 0 || _partitions.Values.Any(state => state.Head is null && state.Blocked is null
                    && CanFit(state.DeferredBytes, buffered, bytes) && !IsRetiring(state.Partition)));

            var remaining = serviceInterval - Stopwatch.GetElapsedTime(lastPoll);
            if (!demand && remaining > TimeSpan.Zero)
            {
                PublishSnapshot();
                WaitForProgress(LimitByCommitDeadline(remaining));
                continue;
            }

            ApplyBackpressure(consumer, buffered, bytes, demand, serviceInterval);
            PublishSnapshot();
            try
            {
                lastPoll = Stopwatch.GetTimestamp();
                var timeout = !demand ? TimeSpan.Zero : buffered == 0 ? POLL_TIMEOUT : TimeSpan.FromMilliseconds(5);
                var record = consumer.Consume(LimitByCommitDeadline(timeout));
                if (_fatalError is { } fatalError) throw new KafkaException(fatalError);
                if (record is not null && !record.IsPartitionEOF)
                {
                    Accept(consumer, record);
                    if (demand && options.CommitBatchSize > 1 && options.Batch is { } batch)
                        CollectAvailable(consumer, batch, record);
                }
                else if (demand && _workers.Count == 0)
                {
                    FlushOffsets(consumer, force: true);
                    if (_checkCoordinatorAt is { } due && Environment.TickCount64 >= due &&
                        _uncommitted == 0 && !_drainRequested && !_lifetime.IsCancellationRequested)
                        CheckIdleCoordinator(consumer, serviceInterval);
                }
            }
            catch (ConsumeException exception) when (!exception.Error.IsFatal && !IsOwnershipLoss(exception))
            {
                // Continue polling so broker callbacks and other partitions remain live. Never acknowledge an error.
                if (!BlockConsumeFailure(consumer, exception)) ObserveConsumerError(exception.Error);
                if (DateTimeOffset.UtcNow >= nextErrorReport)
                {
                    reportFailure(exception, "Kafka input polling failed; no offset was acknowledged.");
                    nextErrorReport = DateTimeOffset.UtcNow + options.RetryDelay;
                }
                _lifetime.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(10));
            }
        }
    }

    private void CollectAvailable(IConsumer<byte[], byte[]> consumer, KafkaBatchWindow batch, ConsumeResult<byte[], byte[]> first)
    {
        var started = Stopwatch.GetTimestamp();
        var bytes = RecordBytes(first);
        var count = 1;
        while (count < batch.MaxMessages && bytes < batch.MaxBytes)
        {
            if (_drainRequested || _lifetime.IsCancellationRequested || isAdmissionClosed() || _workers.Any(worker => worker.Task.IsCompleted)
                || BufferedCount() >= options.MaxBufferedMessages || BufferedBytes() >= options.MaxBufferedBytes) break;
            var remaining = batch.MaxWait - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero && batch.MaxWait != TimeSpan.Zero) break;
            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 0, 20));
            var record = consumer.Consume(LimitByCommitDeadline(timeout));
            if (_fatalError is { } fatal) throw new KafkaException(fatal);
            if (record is null || record.IsPartitionEOF)
            {
                if (timeout == TimeSpan.Zero) break;
                continue;
            }
            Accept(consumer, record);
            bytes += RecordBytes(record);
            count++;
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
        ObserveConsumerError(error);
        if (DateTimeOffset.UtcNow < _nextNativeErrorReport) return;
        _nextNativeErrorReport = DateTimeOffset.UtcNow + options.RetryDelay;
        reportFailure(new KafkaException(error), "Kafka reported a native transport error; input acknowledgment remains explicit.");
    }

    private void ObserveConsumerError(Error error)
    {
        // A single connection notification does not invalidate an established group assignment.
        // It cannot clear an existing failure either. All-broker loss still requires evidence of progress.
        if (error.IsFatal || IsOwnershipLoss(error.Code)) _fatalError = error;
        else if (_state == KafkaConsumerState.Polling || _checkCoordinatorAt.HasValue)
        {
            if (error.Code == ErrorCode.Local_Transport) return;
            if (IsConnectionFailure(error.Code))
            {
                _checkCoordinatorAt ??= NextCoordinatorCheck();
                _state = KafkaConsumerState.Recovering;
                return;
            }
        }
        _checkCoordinatorAt = null;
        _state = KafkaConsumerState.Recovering;
    }

    private static bool IsConnectionFailure(ErrorCode code) =>
        code is ErrorCode.Local_AllBrokersDown or ErrorCode.Local_TimedOut or ErrorCode.Local_Resolve
            or ErrorCode.NetworkException or ErrorCode.BrokerNotAvailable;

    private long NextCoordinatorCheck() =>
        Environment.TickCount64 + Math.Max(1000, (long)options.RetryDelay.TotalMilliseconds);

    private void CheckIdleCoordinator(IConsumer<byte[], byte[]> consumer, TimeSpan timeout)
    {
        // The poll owner serializes this read with assignment callbacks. An unset committed offset is
        // valid for a new idle group. The response proves contact only and never changes a position.
        _checkCoordinatorAt = NextCoordinatorCheck();
        // A confirmed empty shared assignment has no owned partition. Reading the group's position
        // for partition zero still checks the coordinator without claiming that partition.
        var partition = _partitions.Count == 0 ? new TopicPartition(options.Topic, 0)
            : _partitions.Values.FirstOrDefault(state => state.Blocked is null)?.Partition;
        if (partition is null) return;
        try
        {
            var offsets = consumer.Committed([partition], timeout);
            if (offsets.Count == 1 && offsets[0].TopicPartition == partition)
                MarkPolling();
        }
        catch (KafkaException exception) when (!exception.Error.IsFatal && !IsOwnershipLoss(exception))
        {
            // Still unavailable. Keep polling for assignments, records or the next bounded check.
        }
    }

    private void MarkPolling()
    {
        _checkCoordinatorAt = null;
        _state = KafkaConsumerState.Polling;
    }

    private bool BlockConsumeFailure(IConsumer<byte[], byte[]> consumer, ConsumeException exception)
    {
        var record = exception.ConsumerRecord;
        if (record is null || string.IsNullOrEmpty(record.Topic) || !_partitions.ContainsKey(record.TopicPartition) ||
            (record.Offset.Value < 0 && (exception.Error.Code == ErrorCode.Local_Transport || IsConnectionFailure(exception.Error.Code)))) return false;
        // A deserialization or offset-reset error can otherwise be followed by a later readable offset. Fence the
        // partition before continuing to poll; a corrected deployment must explicitly reinitialize this input.
        Retire([record.TopicPartition]);
        _partitions.Add(record.TopicPartition, new PartitionState(record.TopicPartition, ++_epoch)
        {
            Blocked = new(record.Topic, record.Partition.Value, record.Offset.Value, exception.Error.Code.ToString())
        });
        PausePartition(consumer, record.TopicPartition);
        return true;
    }

    private void Lost(IReadOnlyList<TopicPartition> partitions)
    {
        Retire(partitions);
        _checkCoordinatorAt = null;
        _state = KafkaConsumerState.Recovering;
        PublishSnapshot();
    }

    private void Assign(IReadOnlyList<TopicPartition> partitions)
    {
        // The group assignment callback establishes contact even when the topic stays idle.
        // Pending checkpoint failures still take precedence in the published state.
        MarkPolling();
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
            _uncommitted -= state.Checkpoint.Count;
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
        MarkPolling();
        var size = RecordBytes(record);
        var buffered = BufferedCount();
        if (_drainRequested || state.Blocked is not null || IsRetiring(state.Partition)
            || buffered >= options.MaxBufferedMessages || !CanFit(size, buffered, BufferedBytes()))
        {
            // A service poll may assign a partition or return a record larger than the available byte budget.
            state.DeferredBytes = size;
            state.PausedForCapacity = !_drainRequested && state.Blocked is null && !IsRetiring(state.Partition);
            consumer.Seek(record.TopicPartitionOffset);
            PausePartition(consumer, state.Partition);
            return;
        }
        state.DeferredBytes = 0;
        state.Enqueue(record, size);
        _received++;
    }

    private void StartWorkers(int pending)
    {
        if (_drainRequested || isAdmissionClosed() || ActiveWorkCount() >= options.MaxConcurrentPartitions) return;
        foreach (var state in _partitions.Values.OrderBy(state => state.LastStarted))
        {
            if (_lifetime.IsCancellationRequested) break;
            if (ActiveWorkCount() >= options.MaxConcurrentPartitions || pending >= options.MaxUncommittedMessages - ActiveRecords()) break;
            var record = state.Head;
            if (record is null || state.IsRunning || state.Blocked is not null
                || (options.CommitBatchSize == 1 && state.Checkpoint.Count > 0)
                || state.RetryAt > DateTimeOffset.UtcNow || _workers.Any(worker => worker.State.Partition == state.Partition)
                || _retiredStates.Any(retired => retired.Partition == state.Partition)) continue;
            var processingFailure = state.ProcessingFailure;
            if (processingFailure is null) state.Attempts++;
            state.IsRunning = true;
            state.LastStarted = ++_workSequence;
            var token = state.Cancellation.Token;
            var records = state.TakeDelivery(processingFailure is null && options.CommitBatchSize > 1 ? options.Batch : null,
                options.MaxUncommittedMessages - pending - ActiveRecords());
            state.ActiveRecordCount = records.Count;
            if (state.RemainingDelivery == 0) state.RemainingDelivery = records.Count;
            var task = Task.Run(async () =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    var completed = new KafkaDeliveryPrefix(1);
                    if (processingFailure is null)
                        completed = await deliver(records, token);
                    else
                        await KafkaDeliveryFailure.ForwardAsync(deadLetterProducer!, options.DeadLetterTopic!,
                            options.ConsumerGroupId!, record, processingFailure, token);
                    token.ThrowIfCancellationRequested();
                    return new DeliveryResult(completed, null);
                }
                catch (Exception exception) { return new DeliveryResult(default, exception); }
            }, CancellationToken.None);
            _workers.Add(new Worker(state, records.Count, task));
        }
    }

    private void ReportDisposition(Exception failure, string message)
    {
        if (reportDisposition is null) reportFailure(failure, message);
        else reportDisposition(message);
    }

    private void CompleteWorkers()
    {
        for (var index = _workers.Count - 1; index >= 0; index--)
        {
            var worker = _workers[index];
            if (!worker.Task.IsCompleted) continue;
            _workers.RemoveAt(index);
            worker.State.IsRunning = false;
            var result = worker.Task.GetAwaiter().GetResult();
            var failure = result.Failure;
            var state = worker.State;
            if (!IsCurrent(state) || state.Cancellation.IsCancellationRequested || _lifetime.IsCancellationRequested) continue;
            var record = state.Head!;
            if (failure is null)
            {
                var prefix = result.Completed;
                if (prefix.Count < 1 || prefix.Count > worker.Count || prefix.Filtered < 0 || prefix.Filtered > prefix.Count)
                    throw new InvalidOperationException("Kafka delivery reported an invalid completed prefix.");
                if (state.ProcessingFailure is null) _processed += prefix.Count - prefix.Filtered;
                state.Checkpoint.Filtered += prefix.Filtered;
                for (var settled = 0; settled < prefix.Count; settled++) SettleHead(state);
                continue;
            }
            if (isAdmissionClosed() || isAdmissionRefusal?.Invoke(failure) == true)
            {
                // A refusal leaves the head unacknowledged without consuming processing retries or dispatching a dead letter.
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
                ReportDisposition(failure, $"Kafka processing failed at {record.TopicPartitionOffset}; retry {state.Attempts + 1} is pending without acknowledgment.");
                continue;
            }

            var identity = KafkaDeliveryFailure.Describe(record, failure);
            switch (options.ProcessingFailureAction)
            {
                case KafkaFailureAction.LogAndSkip:
                    ReportDisposition(failure, $"Kafka input is skipping {identity} after {state.Attempts} attempts.");
                    state.ProcessingFailure = failure;
                    SettleHead(state);
                    break;
                case KafkaFailureAction.DeadLetter:
                    ReportDisposition(failure, $"Kafka input is forwarding {identity} to '{options.DeadLetterTopic}' after {state.Attempts} attempts.");
                    state.ProcessingFailure = failure;
                    break;
                default:
                    state.Blocked = new(record.Topic, record.Partition.Value, record.Offset.Value, failure.GetType().Name);
                    state.ClearRecords();
                    ReportDisposition(failure, $"Kafka partition {record.TopicPartition} is blocked at offset {record.Offset}; reinitialize after correcting the failure. {identity}");
                    break;
            }
        }
    }

    private bool CanFit(long size, int buffered, long bytes) =>
        buffered == 0 || size <= options.MaxBufferedBytes - bytes;

    private bool IsRetiring(TopicPartition partition) => _retiredStates.Any(state => state.Partition == partition);

    private void ApplyBackpressure(IConsumer<byte[], byte[]> consumer, int buffered, long bytes, bool demand, TimeSpan serviceInterval)
    {
        var shares = Math.Clamp(_partitions.Count, 1, options.MaxConcurrentPartitions);
        var countLimit = Math.Max(1, options.MaxBufferedMessages / shares);
        var byteLimit = Math.Max(1, options.MaxBufferedBytes / shares);
        var now = Environment.TickCount64;
        bool? waitingPeer = null;
        foreach (var state in _partitions.Values)
        {
            // Keep native prefetch intact while waiting for work. Limit an occupied partition when
            // looking for work elsewhere, or when a mandatory service poll has exhausted headroom.
            if (state.BufferPaused)
                state.BufferPaused = state.Count > countLimit / 2 || state.Bytes > byteLimit / 2;
            else if ((demand || buffered >= options.MaxBufferedMessages || bytes >= options.MaxBufferedBytes)
                && (state.Count >= countLimit || state.Bytes >= byteLimit))
                state.BufferPaused = options.Batch is null || now >= state.NextShareCheck
                    || (waitingPeer ??= HasWaitingPartition(consumer));

            // A byte-deferred partition drains its admitted backlog before reopening native prefetch.
            var capacity = state.BufferPaused || buffered >= options.MaxBufferedMessages || bytes >= options.MaxBufferedBytes
                || (state.DeferredBytes > 0 && (state.Head is not null || !CanFit(state.DeferredBytes, buffered, bytes)));
            var fenced = _drainRequested || state.Blocked is not null || IsRetiring(state.Partition);
            state.PausedForCapacity = capacity && !fenced;
            if (capacity || fenced) PausePartition(consumer, state.Partition);
            else if (_paused.Remove(state.Partition))
            {
                consumer.Resume([state.Partition]);
                // Cached watermarks can lag a new arrival. Periodically let idle partitions poll first even
                // when the last fetch showed them caught up. Neither path enlarges the application buffer.
                if (options.Batch is not null) state.NextShareCheck = now + (long)Math.Ceiling(4 * serviceInterval.TotalMilliseconds);
            }
        }
    }

    private bool HasWaitingPartition(IConsumer<byte[], byte[]> consumer)
    {
        foreach (var peer in _partitions.Values)
        {
            if (peer.Head is not null || peer.Blocked is not null || IsRetiring(peer.Partition)) continue;
            // A new assignment starts with no accepted records. Unknown lag uses normal fair sharing.
            try
            {
                var end = consumer.GetWatermarkOffsets(peer.Partition).High;
                if (end == Offset.Unset || end.Value > peer.NextAcceptedOffset) return true;
            }
            catch (KafkaException error) when (!error.Error.IsFatal)
            {
                // A cached watermark can disappear as metadata changes. The owner still handles rebalance on poll.
                return true;
            }
        }
        return false;
    }

    private long RecordBytes(ConsumeResult<byte[], byte[]> record)
    {
        var message = record.Message;
        long bytes = (long)(message.Key?.Length ?? 0) + (message.Value?.Length ?? 0);
        if (message.Headers is not null)
            foreach (var header in message.Headers)
                bytes += (long)Encoding.UTF8.GetByteCount(header.Key) + (header.GetValueBytes()?.Length ?? 0);
        return options.Batch is null ? bytes : bytes + Encoding.UTF8.GetByteCount(record.Topic);
    }

    private void PausePartition(IConsumer<byte[], byte[]> consumer, TopicPartition partition)
    {
        if (_paused.Add(partition)) consumer.Pause([partition]);
    }

    private bool IsCurrent(PartitionState state) => _partitions.TryGetValue(state.Partition, out var current)
        && current.Epoch == state.Epoch && ReferenceEquals(current, state);

    private int BufferedCount() => _partitions.Values.Sum(state => state.Count)
        + _retiredStates.Sum(state => state.IsRunning ? state.ActiveRecordCount : state.CancellationCompletion.IsCompleted ? 0 : 1);

    private long BufferedBytes() => _partitions.Values.Sum(state => state.Bytes) + _retiredStates.Sum(state => state.Bytes);

    private int ActiveRecords() => _workers.Sum(worker => worker.Count);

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
        List<KafkaBlockedPartition>? blocked = null;
        OffsetCheckpoint? lastFailure = null;
        var pressure = 0;
        var retrying = false;
        foreach (var state in _partitions.Values)
        {
            if (state.Blocked is { } failure) (blocked ??= []).Add(failure);
            else if (state.PausedForCapacity && !_drainRequested && _paused.Contains(state.Partition)) pressure++;
            if (state.Checkpoint.Failed && (lastFailure is null || state.Checkpoint.FailureSequence > lastFailure.FailureSequence))
                lastFailure = state.Checkpoint;
            if (state.Head is not null &&
                (state.RetryAt != DateTimeOffset.MinValue || state.ProcessingFailure is not null)) retrying = true;
        }
        var effective = blocked is not null ? KafkaConsumerState.Blocked :
            lastFailure is not null ? KafkaConsumerState.Recovering :
            retrying ? KafkaConsumerState.Retrying : _state;
        var snapshot = new KafkaConsumerSnapshot(effective, _partitions.Count, _paused.Count, BufferedCount(), ActiveWorkCount(),
            _received, _processed, _committed, blocked is null ? [] : blocked.AsReadOnly())
        {
            BufferedBytes = BufferedBytes(), BackpressurePausedPartitions = pressure, LastCommitError = lastFailure?.Error,
            FilteredMessages = _filtered, SkippedMessages = _skipped, DeadLetteredMessages = _deadLettered, UncommittedMessages = _uncommitted
        };
        Volatile.Write(ref _snapshot, snapshot);
        reportSnapshot(snapshot);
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
        internal long NextAcceptedOffset { get; private set; }
        internal bool BufferPaused { get; set; }
        internal bool PausedForCapacity { get; set; }
        internal long NextShareCheck { get; set; }

        internal void Enqueue(ConsumeResult<byte[], byte[]> record, long size)
        {
            _records.Enqueue((record, size));
            NextAcceptedOffset = record.Offset.Value + 1;
            Bytes += size;
        }

        internal IReadOnlyList<ConsumeResult<byte[], byte[]>> TakeDelivery(KafkaBatchWindow? batch, int capacity)
        {
            if (batch is null || Count == 1) return [Head!];
            var limit = Math.Min(capacity, batch.MaxMessages);
            if (RemainingDelivery > 0) limit = Math.Min(limit, RemainingDelivery);
            var result = new List<ConsumeResult<byte[], byte[]>>(Math.Min(limit, Count));
            long bytes = 0;
            foreach (var item in _records)
            {
                if (result.Count == limit || (result.Count > 0 && item.Size > batch.MaxBytes - bytes)) break;
                result.Add(item.Record);
                bytes += item.Size;
            }
            return result;
        }

        internal void RemoveHead() => Bytes -= _records.Dequeue().Size;

        internal void ClearRecords()
        {
            Bytes = IsRunning ? _records.Take(ActiveRecordCount).Sum(item => item.Size) : 0;
            _records.Clear();
        }

        internal int ActiveRecordCount { get; set; }
        internal int RemainingDelivery { get; set; }
        internal long LastStarted { get; set; }
        internal KafkaBlockedPartition? Blocked { get; set; }
        internal Exception? ProcessingFailure { get; set; }
        internal bool IsRunning { get; set; }
        internal OffsetCheckpoint Checkpoint { get; } = new();
        internal int Attempts { get; set; }
        internal DateTimeOffset RetryAt { get; set; }
    }

    private sealed record Worker(PartitionState State, int Count, Task<DeliveryResult> Task);
    private readonly record struct DeliveryResult(KafkaDeliveryPrefix Completed, Exception? Failure);
}
