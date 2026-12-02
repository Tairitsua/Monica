using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.ApplicationRoles;
using Monica.Core.HostedService.Models;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Kafka.Abstractions;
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
    EventMessageRetryPolicy retryPolicy,
    ITopicSubscriptionStatusStore topicStatusStore,
    IObservableInstanceRegistry observableManager,
    IOptions<ModuleHostedServiceOption> hostedServiceOptions,
    IServiceScopeFactory serviceScopeFactory,
    IKafkaClusterConfigProvider clusterConfigProvider,
    IOptions<ModuleEventBusKafkaOption> options,
    ILogger<KafkaEventBusSubscriptionHostedService> logger,
    string? serviceKey = null)
    : EventBusSubscriptionHostedServiceBase(
        subscriptionManager,
        dispatcher,
        topicStatusStore,
        observableManager,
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

    protected override Task CreateExternalSubscriptionForTopicAsync(SubscriptionGroup group, Type eventType, CancellationToken cancellationToken)
    {
        var consumer = new TopicConsumer(group.TopicName, cancellationToken, Consume, group.WorkloadOwner, group.ReceiverInstanceId);
        if (!_consumers.TryAddAndStart(consumer))
        {
            return consumer.StopAsync();
        }

        RecordState($"Started Kafka consumer for topic {group.TopicName}, owner {group.WorkloadOwner ?? "<unowned>"}", HostedServiceState.Running);
        return Task.CompletedTask;
    }

    protected override async Task RemoveExternalSubscriptionForTopicAsync(SubscriptionGroup group, CancellationToken cancellationToken)
    {
        var consumer = _consumers.Remove(group.TopicName, group.WorkloadOwner, group.ReceiverInstanceId);
        if (consumer is null)
        {
            return;
        }

        await consumer.StopAsync();
    }

    protected override async Task DrainExternalSubscriptionForTopicAsync(SubscriptionGroup group, CancellationToken cancellationToken)
    {
        // Keep the consumer visible to host shutdown while a native commit or handler is still outstanding.
        if (_consumers.Find(group.TopicName, group.WorkloadOwner, group.ReceiverInstanceId) is not { } consumer) return;
        try { await consumer.DrainAsync(); }
        finally { _consumers.Remove(group.TopicName, group.WorkloadOwner, group.ReceiverInstanceId); }
    }

    protected override Task DisposeExternalSubscriptionsAsync(CancellationToken cancellationToken)
    {
        var stopTasks = _consumers.Drain().Select(consumer => consumer.StopAsync());
        return Task.WhenAll(stopTasks);
    }

    protected override Task OnStoppingAsync(CancellationToken cancellationToken)
    {
        _consumers.StopAccepting();
        return base.OnStoppingAsync(cancellationToken);
    }

    private void Consume(TopicConsumer topicConsumer)
    {
        var group = new SubscriptionGroup(topicConsumer.TopicName, topicConsumer.WorkloadOwner, topicConsumer.ReceiverInstanceId);
        try
        {
            while (!topicConsumer.CancellationToken.IsCancellationRequested)
            {
                try
                {
                    ConsumeTopic(topicConsumer);
                    return;
                }
                catch (KafkaConsumerRestartRequiredException ex)
                {
                    // Discard an unsafe client without acknowledging a later offset. A fresh member
                    // resumes from the broker's last committed position, including after rebalances.
                    ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Recovering,
                        "Kafka consumer ownership or position changed; recreating the consumer", ex);
                    Task.Delay(options.Value.ConsumerErrorBackoff, topicConsumer.CancellationToken).GetAwaiter().GetResult();
                }
            }
        }
        catch (OperationCanceledException) when (topicConsumer.CancellationToken.IsCancellationRequested)
        {
            // Expected during unsubscribe and shutdown.
        }
        catch (Exception ex)
        {
            ReportSubscriptionState(
                group, TopicSubscriptionRuntimeState.Failed,
                $"Kafka consumer loop terminated for topic {topicConsumer.TopicName}; " +
                "the topic will not receive messages until the application restarts it",
                ex);

            RecordState($"Kafka consumer stopped for topic {topicConsumer.TopicName}", HostedServiceState.Degraded, ex);
        }
    }

    private void ConsumeTopic(TopicConsumer topicConsumer)
    {
        var cancellationToken = topicConsumer.CancellationToken;
        var group = new SubscriptionGroup(topicConsumer.TopicName, topicConsumer.WorkloadOwner, topicConsumer.ReceiverInstanceId);
        var cluster = clusterConfigProvider.GetDirectEventBusCluster();
        var consumerConfig = KafkaClientConfigFactory.BuildConsumerConfig(cluster, options.Value, ServiceKey, topicConsumer.WorkloadOwner, topicConsumer.ReceiverInstanceId);
        var hasProvenHealthy = false;
        var assignmentVersion = 0;
        using var consumer = new ConsumerBuilder<byte[], byte[]>(consumerConfig)
            .SetPartitionsAssignedHandler((client, partitions) =>
            {
                assignmentVersion++;
                // Fix the initial tail before admitting live clients. Persist it even on an idle
                // partition so recreating this consumer resumes without another jump to latest.
                var positions = topicConsumer.ReceiverInstanceId.HasValue
                    ? ResolveInstancePositions(client, partitions, options.Value.ConsumerSessionTimeout)
                    : partitions.Select(partition => new TopicPartitionOffset(partition, Offset.Unset)).ToList();
                hasProvenHealthy = !topicConsumer.ReceiverInstanceId.HasValue || partitions.Count > 0;
                ReportSubscriptionState(group, hasProvenHealthy
                    ? TopicSubscriptionRuntimeState.Healthy : TopicSubscriptionRuntimeState.Subscribing,
                    $"Kafka group '{consumerConfig.GroupId}' assigned {partitions.Count} partition(s)");
                return positions;
            })
            .SetPartitionsRevokedHandler((_, _) =>
            {
                assignmentVersion++;
                hasProvenHealthy = false;
                ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Subscribing,
                    $"Kafka group '{consumerConfig.GroupId}' is rebalancing");
            })
            .SetPartitionsLostHandler((_, _) =>
            {
                assignmentVersion++;
                hasProvenHealthy = false;
                ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Recovering,
                    $"Kafka group '{consumerConfig.GroupId}' lost partition ownership");
            })
            .Build();
        consumer.Subscribe(topicConsumer.TopicName);
        ConsumeResult<byte[], byte[]>? pending = null;
        var batchSubscription = SubscriptionManager.GetAll().SingleOrDefault(subscription => subscription.IsBatch
            && subscription.Scope == EventSubscriptionScope.Distributed && subscription.ServiceKey == ServiceKey
            && subscription.TopicName == topicConsumer.TopicName && subscription.WorkloadOwner == topicConsumer.WorkloadOwner
            && subscription.ReceiverInstanceId == topicConsumer.ReceiverInstanceId && subscription.State == EventSubscriptionState.Active);

        var policy = options.Value.ResolveFailurePolicy(topicConsumer.TopicName, ServiceKey, topicConsumer.WorkloadOwner, batchSubscription is not null);
        using var deadLetterProducer = policy.Action == KafkaFailureAction.DeadLetter
            ? new ProducerBuilder<byte[], byte[]>(KafkaClientConfigFactory.BuildProducerConfig(cluster, options.Value)).Build()
            : null;

        async Task HandleExhaustedAsync(ConsumeResult<byte[], byte[]> record, Exception failure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = KafkaDeliveryFailure.Describe(record, failure);
            var detail = $"Kafka processing exhausted at {identity}, action={policy.Action}, group={consumerConfig.GroupId}";
            TopicStatusStore.ReportError(ServiceKey, topicConsumer.TopicName, detail, failure);
            RecordState(detail, HostedServiceState.Degraded, failure);
            Logger.LogError(failure, "Kafka processing exhausted at {Identity}, action={Action}, group={ConsumerGroup}",
                identity, policy.Action, consumerConfig.GroupId);
            if (policy.Action == KafkaFailureAction.Block)
                throw new KafkaProcessingBlockedException($"Kafka consumer blocked at {identity}.", failure);
            if (policy.Action == KafkaFailureAction.DeadLetter)
            {
                try
                {
                    await KafkaDeliveryFailure.ForwardAsync(deadLetterProducer!, policy.DeadLetterTopic!,
                        consumerConfig.GroupId, record, failure, cancellationToken);
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new KafkaConsumerRestartRequiredException($"Kafka dead-letter handoff failed at {identity}.", error);
                }
            }
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = pending ?? consumer.Consume(cancellationToken);
                pending = null;
                if (result?.Message is null)
                {
                    continue;
                }
                using var settlement = topicConsumer.TryEnterDelivery();
                if (settlement is null) return;
                if (batchSubscription is not null)
                {
                    try
                    {
                        var batch = KafkaEventBatchReceiver.Collect(consumer, result, options.Value.ReceiveBatch,
                            () => assignmentVersion, cancellationToken);
                        pending = batch.Pending;
                        foreach (var partition in batch.PartitionGroups)
                        {
                            KafkaEventBatchReceiver.Deliver(partition,
                                records => Dispatcher.DispatchBatchAsync(
                                    records.Select(record => CreateReceivedMessage(record, ServiceKey)).ToArray(), batchSubscription.Id, cancellationToken),
                                (record, count) =>
                                {
                                    consumer.Commit(record);
                                    for (var index = 0; index < count; index++)
                                        TopicStatusStore.ReportMessageProcessed(ServiceKey, topicConsumer.TopicName);
                                }, retryPolicy, cancellationToken, HandleExhaustedAsync);
                        }
                    }
                    catch (KafkaProcessingBlockedException) { throw; }
                    catch (KafkaConsumerRestartRequiredException) { throw; }
                    catch (Exception failure) when (failure is not RoleUnavailableException && !cancellationToken.IsCancellationRequested)
                    {
                        // Collection may have read ahead. Recreate instead of advancing past any retained record.
                        throw new KafkaConsumerRestartRequiredException("Kafka batch collection failed before acknowledgment.", failure);
                    }
                    continue;
                }
                var processed = CommitAfterHandling(
                    () => HandleExternalMessageAsync(
                        CreateReceivedMessage(result, ServiceKey), cancellationToken, topicConsumer.WorkloadOwner, topicConsumer.ReceiverInstanceId),
                    () => consumer.Commit(result),
                    () => consumer.Seek(result.TopicPartitionOffset),
                    failure => HandleExhaustedAsync(result, failure),
                    retryPolicy, cancellationToken);

                if (processed)
                {
                    TopicStatusStore.ReportMessageProcessed(ServiceKey, topicConsumer.TopicName);
                }

                if (!hasProvenHealthy)
                {
                    hasProvenHealthy = true;
                    ReportSubscriptionState(
                        group, TopicSubscriptionRuntimeState.Healthy,
                        $"Kafka consumer is delivering messages for topic {topicConsumer.TopicName}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (RoleUnavailableException refusal)
            {
                ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Stopped, refusal.Message);
                break;
            }
            catch (KafkaConsumerRestartRequiredException)
            {
                // After a failed seek, this consumer cannot safely commit any later offset.
                throw;
            }
            catch (KafkaProcessingBlockedException)
            {
                // Exhaustion is terminal for this topic/owner; an operator can repair and restart it.
                throw;
            }
            catch (KafkaException ex) when (IsOwnershipLoss(ex))
            {
                throw new KafkaConsumerRestartRequiredException("Kafka consumer lost partition ownership.", ex);
            }
            catch (KafkaException ex) when (ex.Error.IsFatal)
            {
                throw;
            }
            catch (Exception ex)
            {
                hasProvenHealthy = false;
                ReportSubscriptionState(
                    group, TopicSubscriptionRuntimeState.Recovering,
                    $"Kafka consumer failed for topic {topicConsumer.TopicName}; retrying after backoff",
                    ex);

                RecordState($"Kafka consumer failed for topic {topicConsumer.TopicName}", HostedServiceState.Degraded, ex);
                try
                {
                    Task.Delay(options.Value.ConsumerErrorBackoff, cancellationToken).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        // Consumer.Close enters a librdkafka LeaveGroup path that can dereference a missing
        // coordinator. Consumer.Dispose uses NO_CONSUMER_CLOSE instead.
    }

    private static List<TopicPartitionOffset> ResolveInstancePositions(IConsumer<byte[], byte[]> client,
        List<TopicPartition> partitions, TimeSpan timeout)
    {
        if (partitions.Count == 0) return [];
        var positions = client.Committed(partitions, timeout);
        var initial = new List<TopicPartitionOffset>();
        for (var index = 0; index < positions.Count; index++)
        {
            var position = positions[index];
            if (position.Offset != Offset.Unset) continue;
            var end = client.QueryWatermarkOffsets(position.TopicPartition, timeout).High;
            positions[index] = new TopicPartitionOffset(position.TopicPartition, end);
            initial.Add(positions[index]);
        }
        if (initial.Count > 0) client.Commit(initial);
        return positions;
    }

    internal static bool CommitAfterHandling(
        Func<Task> handle, Action commit, Action rewind, Func<Exception, Task> reject,
        EventMessageRetryPolicy retryPolicy,
        CancellationToken cancellationToken = default)
    {
        var processed = true;
        try
        {
            try
            {
                retryPolicy.ExecuteAsync(handle, cancellationToken).GetAwaiter().GetResult();
            }
            catch (Exception failure) when (failure is not RoleUnavailableException && !cancellationToken.IsCancellationRequested)
            {
                // End exhausted processing only after the last attempt's transaction and scope unwind.
                cancellationToken.ThrowIfCancellationRequested();
                reject(failure).GetAwaiter().GetResult();
                processed = false;
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // The caller disposes this consumer without advancing its broker position.
            throw;
        }
        catch (Exception failure) when (failure is RoleUnavailableException or KafkaProcessingBlockedException or KafkaConsumerRestartRequiredException)
        {
            throw;
        }
        catch (Exception failure)
        {
            // Failure to record the terminal disposition must retain the same delivery identity.
            RewindOrThrow(rewind, failure);
            throw;
        }

        try
        {
            commit();
        }
        catch (KafkaException ex) when (IsOwnershipLoss(ex))
        {
            // A rebalance may have transferred the partition after processing. Seeking it is
            // invalid; the new owner retries the original record from its committed position.
            throw new KafkaConsumerRestartRequiredException("Kafka partition ownership changed before acknowledgment.", ex);
        }
        catch (Exception failure)
        {
            RewindOrThrow(rewind, failure);
            throw;
        }

        return processed;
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
        return new EventMessage(metadata, EventSubscriptionScope.Distributed, result.Message.Value);
    }

    // A protocol mismatch consumes the same finite budget as any other processing failure.
    internal sealed class KafkaNativeEnvelopeException(string message) : Exception(message)
    {
    }

    private static bool IsOwnershipLoss(KafkaException exception)
        => IsOwnershipLoss(exception.Error.Code)
            || exception is TopicPartitionOffsetException partitionFailure
                && partitionFailure.Results.Any(result => IsOwnershipLoss(result.Error.Code));

    private static bool IsOwnershipLoss(ErrorCode code)
        => code is ErrorCode.Local_State or ErrorCode.Local_AssignmentLost or ErrorCode.Local_MaxPollExceeded
            or ErrorCode.IllegalGeneration or ErrorCode.UnknownMemberId or ErrorCode.RebalanceInProgress;

    private static void RewindOrThrow(Action rewind, Exception originalFailure)
    {
        try
        {
            rewind();
        }
        catch (Exception seekFailure)
        {
            throw new KafkaConsumerRestartRequiredException(
                "Kafka failed to rewind an unacknowledged message; the consumer must restart from its committed position.",
                new AggregateException(originalFailure, seekFailure));
        }
    }

    internal sealed class KafkaProcessingBlockedException(string message, Exception cause) : Exception(message, cause);

    internal sealed class KafkaConsumerRestartRequiredException(string message, Exception innerException)
        : Exception(message, innerException)
    {
    }

    /// <summary>
    /// Owns publication and draining of topic consumers across service lifecycle transitions.
    /// </summary>
    internal sealed class TopicConsumerRegistry
    {
        private readonly object _lifecycleLock = new();
        private readonly Dictionary<(string TopicName, string? WorkloadOwner, Guid? ReceiverInstanceId), TopicConsumer> _consumers = new();
        private bool _isAccepting = true;

        internal bool TryAddAndStart(TopicConsumer consumer)
        {
            lock (_lifecycleLock)
            {
                var key = (consumer.TopicName, consumer.WorkloadOwner, consumer.ReceiverInstanceId);
                if (!_isAccepting || !_consumers.TryAdd(key, consumer))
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

        internal TopicConsumer? Remove(string topicName, string? workloadOwner = null, Guid? receiverInstanceId = null)
        {
            lock (_lifecycleLock)
            {
                return _consumers.Remove((topicName, workloadOwner, receiverInstanceId), out var consumer)
                    ? consumer
                    : null;
            }
        }

        internal TopicConsumer? Find(string topicName, string? workloadOwner, Guid? receiverInstanceId = null)
        {
            lock (_lifecycleLock) return _consumers.GetValueOrDefault((topicName, workloadOwner, receiverInstanceId));
        }

        internal IReadOnlyList<TopicConsumer> Drain()
        {
            lock (_lifecycleLock)
            {
                var consumers = _consumers.Values.ToList();
                _consumers.Clear();
                return consumers;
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
        private readonly Action<TopicConsumer> _consume;
        private readonly RoleWorkAdmission _settlements = new();
        private Task? _consumerTask;
        private Task? _stopTask;

        internal TopicConsumer(
            string topicName,
            CancellationToken cancellationToken,
            Action<TopicConsumer> consume,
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

        internal RoleWorkAdmission.Lease? TryEnterDelivery() => _settlements.TryEnter();

        internal async Task DrainAsync()
        {
            await _settlements.CloseAndDrainAsync().ConfigureAwait(false);
            await StopAsync().ConfigureAwait(false);
        }

        internal bool TryStart()
        {
            lock (_lifecycleLock)
            {
                if (_consumerTask is not null || _stopTask is not null)
                {
                    return false;
                }

                // Native polling and offset operations block. Keep them on this dedicated worker
                // across handler completion, backoff and client recreation.
                _consumerTask = Task.Factory.StartNew(
                    () => _consume(this),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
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
