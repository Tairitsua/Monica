using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Models;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Kafka.Services.Support;
using Monica.EventBus.Models;
using Monica.EventBus.Services.Support;
using Monica.Modules;
using Monica.Kafka;

namespace Monica.EventBus.Kafka.Providers.ConfluentKafka;

/// <summary>
/// Hosted service that owns Kafka consumers for active distributed EventBus subscriptions.
/// </summary>
internal sealed class KafkaEventBusSubscriptionHostedService(
    IEventSubscriptionRegistry subscriptionManager,
    IEventReceiveDispatcher dispatcher,
    KafkaMessageRetryPolicy retryPolicy,
    ITopicSubscriptionStatusStore topicStatusStore,
    IOptions<ModuleHostedServiceOption> hostedServiceOptions,
    IServiceScopeFactory serviceScopeFactory,
    IKafkaClusterConfigProvider clusterConfigProvider,
    IOptions<ModuleEventBusKafkaOption> options,
    ILogger<KafkaEventBusSubscriptionHostedService> logger,
    string? serviceKey = null,
    KafkaRuntimeBindings? runtimeBindings = null)
    : EventBusSubscriptionHostedServiceBase(
        subscriptionManager,
        dispatcher,
        topicStatusStore,
        hostedServiceOptions,
        serviceScopeFactory,
        logger,
        serviceKey)
{
    private readonly TopicConsumerRegistry _consumers = new();

    /// <inheritdoc />
    public override string ServiceName => $"KafkaEventBus{(ServiceKey is null ? string.Empty : $"_{ServiceKey}")}";

    /// <inheritdoc />
    public override string? ServiceGroupId => nameof(ModuleEventBus);

    /// <inheritdoc />
    protected override EventBusProviderKind ProviderKind => EventBusProviderKind.Kafka;

    protected override bool GroupSubscriptionsByWorkloadOwner => true;

    protected override bool SupportsBatchReceiving => true;

    protected override string? GetTopicRestartReason(string topicName) => _consumers.GetRestartReason(topicName);

    protected override Task CreateExternalSubscriptionForTopicAsync(SubscriptionGroup group, Type eventType, CancellationToken cancellationToken)
    {
        var consumer = new TopicConsumer(group.TopicName, cancellationToken, Consume, group.WorkloadOwner, group.ReceiverInstanceId);
        if (!_consumers.TryAddAndStart(consumer))
        {
            if (_consumers.RequiresRestart(consumer))
                ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Failed, TopicConsumerRegistry.CLEANUP_FAILURE);
            return consumer.StopAsync();
        }

        RecordState($"Started Kafka consumer for topic {group.TopicName}, owner {group.WorkloadOwner ?? "<unowned>"}", HostedServiceState.Running);
        return Task.CompletedTask;
    }

    protected override Task RemoveExternalSubscriptionForTopicAsync(SubscriptionGroup group, CancellationToken cancellationToken)
        => _consumers.RemoveAsync(group.TopicName, group.WorkloadOwner, group.ReceiverInstanceId);

    protected override Task DisposeExternalSubscriptionsAsync(CancellationToken cancellationToken)
        => _consumers.StopAllAsync();

    protected override Task OnStoppingAsync(CancellationToken cancellationToken)
    {
        _consumers.StopAccepting();
        return base.OnStoppingAsync(cancellationToken);
    }

    private async Task Consume(TopicConsumer subscription)
    {
        var group = new SubscriptionGroup(subscription.TopicName, subscription.WorkloadOwner, subscription.ReceiverInstanceId);
        var token = subscription.CancellationToken;
        try
        {
            var cluster = clusterConfigProvider.GetCluster();
            var config = KafkaClientConfigFactory.BuildConsumerConfig(cluster, options.Value, ServiceKey, group.WorkloadOwner, group.ReceiverInstanceId);
            var batch = SubscriptionManager.GetAll().SingleOrDefault(s => s.IsBatch && s.Locality == EventTransportLocality.CrossHost
                && s.ServiceKey == ServiceKey && s.TopicName == group.TopicName && s.WorkloadOwner == group.WorkloadOwner
                && s.ReceiverInstanceId == group.ReceiverInstanceId && s.State == EventSubscriptionState.Active);
            var policy = options.Value.ResolveFailurePolicy(group.TopicName, ServiceKey, group.WorkloadOwner, batch is not null);
            using var producer = policy.Action == KafkaFailureAction.DeadLetter
                ? new ProducerBuilder<byte[], byte[]>(KafkaClientConfigFactory.BuildProducerConfig(cluster, options.Value)).Build()
                : null;

            using var registration = runtimeBindings?.Register(new(cluster.ClusterId, cluster.BootstrapServers, cluster.SecurityProtocol,
                group.TopicName, config.GroupId, null));
            var window = options.Value.ReceiveBatch;
            var settings = new KafkaConsumerSettings(group.TopicName, config.GroupId)
            {
                Batch = batch is null ? null : new(window.MaxMessages, window.MaxBytes, window.MaxWait),
                MaxConcurrentPartitions = options.Value.MaxConcurrentPartitions,
                CommitBatchSize = options.Value.CommitBatchSize,
                CommitInterval = options.Value.CommitInterval,
                MaxBufferedMessages = Math.Max(options.Value.MaxConcurrentPartitions, batch is null ? 64 : Math.Max(64, window.MaxMessages)),
                MaxBufferedBytes = batch is null ? 64L << 20 : Math.Max(64L << 20, window.MaxBytes),
                MaxUncommittedMessages = batch is null ? 256 : Math.Max(256, window.MaxMessages),
                ConsumerMaxPollInterval = options.Value.ConsumerMaxPollInterval,
                RetryDelay = options.Value.ConsumerErrorBackoff,
                ProcessingFailureAction = policy.Action,
                ProcessingMaxAttempts = 1, // The EventBus owns handler retry budgets.
                DeadLetterTopic = policy.DeadLetterTopic
            };
            (KafkaConsumerState Engine, TopicSubscriptionRuntimeState Runtime, KafkaBlockedPartition? Block, string? CommitError)? previous = null;
            using var progress = new CheckpointProgress(TopicStatusStore, ServiceKey, group.TopicName);
            void ReportSnapshot(KafkaConsumerSnapshot snapshot)
            {
                progress.Update(snapshot);
                var state = GetRuntimeState(snapshot, group.ReceiverInstanceId.HasValue);
                var blocked = snapshot.BlockedPartitions.Count > 0 ? snapshot.BlockedPartitions[0] : null;
                var current = (snapshot.State, state, blocked, snapshot.LastCommitError);
                if (previous == current) return;
                previous = current;
                var detail = state switch
                {
                    TopicSubscriptionRuntimeState.Blocked when blocked is not null =>
                        $"Kafka partition {blocked.Partition} is blocked at offset {blocked.Offset} ({blocked.Reason}). Repair the cause and restart the consumer.",
                    TopicSubscriptionRuntimeState.Healthy => $"Kafka group '{config.GroupId}' has an assignment.",
                    TopicSubscriptionRuntimeState.Subscribing => $"Waiting for Kafka group '{config.GroupId}' assignment.",
                    TopicSubscriptionRuntimeState.Failed => TopicConsumerRegistry.CLEANUP_FAILURE,
                    TopicSubscriptionRuntimeState.Stopped => "Kafka consumer stopped.",
                    _ when snapshot.LastCommitError is { } error => $"Kafka is retrying an unconfirmed offset ({error}).",
                    _ when snapshot.State == KafkaConsumerState.Retrying => "Kafka is retrying delivery.",
                    _ => "Kafka is recovering the subscription."
                };
                ReportSubscriptionState(group, state, detail);
                if (state == TopicSubscriptionRuntimeState.Failed) subscription.RequestDrain();
            }

            IConsumer<byte[], byte[]> CreateConsumer(KafkaConsumerCallbacks callbacks)
            {
                return new ConsumerBuilder<byte[], byte[]>(config)
                    .SetErrorHandler((_, error) => callbacks.Error?.Invoke(error))
                    .SetPartitionsAssignedHandler((client, partitions) =>
                    {
                        var positions = group.ReceiverInstanceId.HasValue
                            ? ResolveInstancePositions(client, partitions, options.Value.ConsumerSessionTimeout)
                            : partitions.Select(p => new TopicPartitionOffset(p, Offset.Unset)).ToList();
                        callbacks.Assigned(partitions);
                        return positions;
                    })
                    .SetPartitionsRevokedHandler((_, partitions) =>
                        callbacks.Revoked(partitions.Select(p => p.TopicPartition).ToArray()))
                    .SetPartitionsLostHandler((_, partitions) =>
                        callbacks.Lost(partitions.Select(p => p.TopicPartition).ToArray())).Build();
            }

            async Task<int> Deliver(IReadOnlyList<ConsumeResult<byte[], byte[]>> records, CancellationToken cancellationToken)
            {
                if (batch is not null)
                    return await KafkaEventBatchReceiver.DeliverPrefixAsync(records,
                        slice => Dispatcher.DispatchBatchAsync(slice.Select(r => CreateReceivedMessage(r, ServiceKey)).ToArray(), batch.Id, cancellationToken),
                        retryPolicy, cancellationToken);
                await retryPolicy.ExecuteAsync(() => HandleExternalMessageAsync(CreateReceivedMessage(records[0], ServiceKey),
                    cancellationToken, group.WorkloadOwner, group.ReceiverInstanceId), cancellationToken);
                return 1;
            }

            var engine = new KafkaConsumerEngine(settings, CreateConsumer, producer, Deliver, () => subscription.AdmissionClosed,
                (error, detail) =>
                {
                    TopicStatusStore.ReportError(ServiceKey, group.TopicName, detail, error);
                    Logger.LogError(error, "{InstanceId} {KafkaDeliveryError}", RuntimeInfo.InstanceId, detail);
                },
                ReportSnapshot,
                subscription.HandleRefusal,
                confirmed =>
                {
                    for (var index = 0; index < confirmed; index++)
                        TopicStatusStore.ReportMessageProcessed(ServiceKey, group.TopicName);
                });
            try
            {
                await engine.StartAsync(token);
                await subscription.DrainRequested.WaitAsync(token);
            }
            finally
            {
                try { await engine.StopAsync(subscription.DrainRequested.IsCompleted ? token : null); }
                catch
                {
                    _consumers.ReportCleanupFailure(subscription);
                    throw;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            var reason = _consumers.RequiresRestart(subscription)
                ? TopicConsumerRegistry.CLEANUP_FAILURE : $"Kafka subscription failed for '{group.TopicName}'.";
            ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Failed, reason, error);
            RecordState(reason, HostedServiceState.Degraded, error);
        }
    }

    // Engines report cumulative totals independently, even for concurrent owners of the same topic.
    internal sealed class CheckpointProgress(ITopicSubscriptionStatusStore store, string? key, string topic) : IDisposable
    {
        private long _skipped;
        private long _deadLettered;
        private int _pending;

        internal void Update(KafkaConsumerSnapshot snapshot)
        {
            var skipped = snapshot.SkippedMessages - _skipped;
            var deadLettered = snapshot.DeadLetteredMessages - _deadLettered;
            var pending = snapshot.UncommittedMessages - _pending;
            if (skipped == 0 && deadLettered == 0 && pending == 0) return;
            store.ReportCheckpointChanges(key, topic, skipped, deadLettered, pending);
            _skipped = snapshot.SkippedMessages;
            _deadLettered = snapshot.DeadLetteredMessages;
            _pending = snapshot.UncommittedMessages;
        }

        public void Dispose()
        {
            if (_pending != 0) store.ReportCheckpointChanges(key, topic, 0, 0, -_pending);
            _pending = 0;
        }
    }

    internal static TopicSubscriptionRuntimeState GetRuntimeState(KafkaConsumerSnapshot snapshot, bool perInstance) =>
        snapshot.State switch
        {
            KafkaConsumerState.Polling when !perInstance || snapshot.AssignedPartitions > 0 => TopicSubscriptionRuntimeState.Healthy,
            KafkaConsumerState.Starting or KafkaConsumerState.Polling => TopicSubscriptionRuntimeState.Subscribing,
            KafkaConsumerState.Blocked => TopicSubscriptionRuntimeState.Blocked,
            KafkaConsumerState.Failed => TopicSubscriptionRuntimeState.Failed,
            KafkaConsumerState.Stopped => TopicSubscriptionRuntimeState.Stopped,
            _ => TopicSubscriptionRuntimeState.Recovering
        };

    internal static List<TopicPartitionOffset> ResolveInstancePositions(IConsumer<byte[], byte[]> client,
        List<TopicPartition> partitions, TimeSpan timeout)
    {
        if (partitions.Count == 0) return [];
        var positions = client.Committed(partitions, timeout);
        if (positions.Count != partitions.Count || !partitions.ToHashSet().SetEquals(positions.Select(position => position.TopicPartition)))
            throw new InvalidOperationException("Kafka did not return positions for the entire instance assignment.");
        var initial = new List<TopicPartitionOffset>();
        for (var index = 0; index < positions.Count; index++)
        {
            var position = positions[index];
            if (position.Offset.Value >= 0) continue;
            if (position.Offset != Offset.Unset)
                throw new InvalidOperationException($"Kafka returned an invalid position for {position.TopicPartition}.");
            var end = client.QueryWatermarkOffsets(position.TopicPartition, timeout).High;
            if (end.Value < 0)
                throw new InvalidOperationException($"Kafka returned an invalid end offset for {position.TopicPartition}.");
            positions[index] = new TopicPartitionOffset(position.TopicPartition, end);
            initial.Add(positions[index]);
        }
        if (initial.Count > 0) client.Commit(initial);
        return positions;
    }

    internal static EventMessage CreateReceivedMessage(ConsumeResult<byte[], byte[]> result, string? serviceKey)
    {
        string? Header(string name)
        {
            var value = result.Message?.Headers?.LastOrDefault(header => header.Key == name)?.GetValueBytes();
            return value is null ? null : Encoding.UTF8.GetString(value);
        }

        string RequiredHeader(string name)
        {
            var value = Header(name);
            return !string.IsNullOrWhiteSpace(value) ? value
                : throw new KafkaNativeEnvelopeException(
                    $"Kafka message on topic '{result.Topic}' lacks required native EventBus header '{name}'. " +
                    "Drain the CloudEvents with their original consumer before switching producers.");
        }

        var metadata = new EventDeliveryMetadata(
            RequiredHeader("monica-message-id"), RequiredHeader("monica-source"), RequiredHeader("monica-event-name"),
            result.Topic, serviceKey, Header("traceparent"), Header("tracestate"));
        if (result.Message?.Value is null)
        {
            throw new EventMessageDeserializationException($"Kafka message on topic '{result.Topic}' has a null body.");
        }

        metadata = metadata with { TransportKey = result.Message.Key is null ? null : Encoding.UTF8.GetString(result.Message.Key) };
        return new EventMessage(metadata, result.Message.Value);
    }

    // A protocol mismatch consumes the same finite budget as any other processing failure.
    internal sealed class KafkaNativeEnvelopeException(string message) : Exception(message)
    {
    }

    /// <summary>
    /// Owns publication and draining of topic consumers across service lifecycle transitions.
    /// </summary>
    internal sealed class TopicConsumerRegistry
    {
        private readonly object _lifecycleLock = new();
        internal const string CLEANUP_FAILURE = "Kafka consumer cleanup failed. Restart the host before reusing the group.";
        private readonly Dictionary<(string TopicName, string? WorkloadOwner, Guid? ReceiverInstanceId), TopicConsumer> _consumers = [];
        private readonly HashSet<(string TopicName, string? WorkloadOwner, Guid? ReceiverInstanceId)> _unsafeGroups = [];
        private bool _isAccepting = true;

        internal bool TryAddAndStart(TopicConsumer consumer)
        {
            lock (_lifecycleLock)
            {
                var key = (consumer.TopicName, consumer.WorkloadOwner, consumer.ReceiverInstanceId);
                if (!_isAccepting || _unsafeGroups.Contains(key) || !_consumers.TryAdd(key, consumer))
                {
                    return false;
                }

                if (consumer.TryStart())
                {
                    return true;
                }

                _consumers.Remove(key);
                return false;
            }
        }

        internal void ReportCleanupFailure(TopicConsumer consumer)
        {
            lock (_lifecycleLock) _unsafeGroups.Add((consumer.TopicName, consumer.WorkloadOwner, consumer.ReceiverInstanceId));
        }

        internal bool RequiresRestart(TopicConsumer consumer)
        {
            lock (_lifecycleLock) return _unsafeGroups.Contains((consumer.TopicName, consumer.WorkloadOwner, consumer.ReceiverInstanceId));
        }

        internal string? GetRestartReason(string topicName)
        {
            lock (_lifecycleLock)
            {
                foreach (var unsafeGroup in _unsafeGroups)
                    if (unsafeGroup.TopicName == topicName)
                        return $"Owner '{unsafeGroup.WorkloadOwner ?? "<unowned>"}': {CLEANUP_FAILURE}";
                return null;
            }
        }

        internal Task RemoveAsync(string topicName, string? workloadOwner, Guid? receiverInstanceId = null)
        {
            TopicConsumer? consumer;
            lock (_lifecycleLock) _consumers.TryGetValue((topicName, workloadOwner, receiverInstanceId), out consumer);
            return consumer is null ? Task.CompletedTask : StopAndRemoveAsync(consumer);
        }

        internal Task StopAllAsync()
        {
            TopicConsumer[] current;
            lock (_lifecycleLock) current = _consumers.Values.ToArray();
            return Task.WhenAll(current.Select(StopAndRemoveAsync));
        }

        private async Task StopAndRemoveAsync(TopicConsumer consumer)
        {
            // Keep the key occupied through native cleanup, including publication of any restart requirement.
            try { await consumer.StopAsync(); }
            catch
            {
                ReportCleanupFailure(consumer);
                throw;
            }
            finally
            {
                lock (_lifecycleLock)
                {
                    var key = (consumer.TopicName, consumer.WorkloadOwner, consumer.ReceiverInstanceId);
                    if (_consumers.GetValueOrDefault(key) == consumer) _consumers.Remove(key);
                }
            }
        }

        internal void StopAccepting()
        {
            lock (_lifecycleLock)
            {
                _isAccepting = false;
            }
        }
    }

    /// <summary>
    /// Owns the execution and cancellation lifetime of one topic consumer.
    /// </summary>
    internal sealed class TopicConsumer
    {
        private readonly object _lifecycleLock = new();
        private readonly CancellationTokenSource _cancellationTokenSource;
        private readonly Func<TopicConsumer, Task> _consume;
        private readonly TaskCompletionSource _draining = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _consumerTask;
        private Task? _stopTask;

        internal TopicConsumer(
            string topicName,
            CancellationToken cancellationToken,
            Func<TopicConsumer, Task> consume,
            string? workloadOwner = null, Guid? receiverInstanceId = null)
        {
            TopicName = topicName;
            WorkloadOwner = workloadOwner;
            ReceiverInstanceId = receiverInstanceId;
            _consume = consume;
            _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            CancellationToken = _cancellationTokenSource.Token;
        }

        public string TopicName { get; }

        public string? WorkloadOwner { get; }
        public Guid? ReceiverInstanceId { get; }

        public CancellationToken CancellationToken { get; }

        internal Task DrainRequested => _draining.Task;
        internal bool AdmissionClosed => DrainRequested.IsCompleted || CancellationToken.IsCancellationRequested;
        internal void RequestDrain() => _draining.TrySetResult();

        internal bool HandleRefusal(Exception failure)
        {
            if (failure is not EventDeliveryNotAcceptedException) return false;
            RequestDrain();
            return true;
        }

        internal async Task DrainAsync()
        {
            Task? running;
            lock (_lifecycleLock)
            {
                RequestDrain();
                running = _consumerTask;
            }
            try { if (running is not null) await running; }
            finally { await StopAsync(); }
        }

        internal bool TryStart()
        {
            lock (_lifecycleLock)
            {
                if (_consumerTask is not null || _stopTask is not null)
                {
                    return false;
                }

                _consumerTask = Task.Run(() => _consume(this));
                return true;
            }
        }

        internal Task StopAsync()
        {
            lock (_lifecycleLock)
            {
                // Registry publication can race with removal, so shutdown must capture startup atomically.
                return _stopTask ??= StopCoreAsync(_consumerTask);
            }
        }

        private async Task StopCoreAsync(Task? consumerTask)
        {
            try
            {
                await _cancellationTokenSource.CancelAsync();
            }
            finally
            {
                try
                {
                    if (consumerTask is not null)
                    {
                        await consumerTask;
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected during unsubscribe and shutdown.
                }
                finally
                {
                    _cancellationTokenSource.Dispose();
                }
            }
        }
    }
}
