using System.Runtime.InteropServices;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Monica.Kafka;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Models;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Providers.Kafka;

/// <summary>Owns native Kafka clients and explicitly acknowledges completed pipeline deliveries.</summary>
/// <remarks>
/// Input retains one unacknowledged head per partition. After finite retries the input applies its configured failure action.
/// Reinitialization drains the old runtime and resumes from committed offsets.
/// A native client disposal failure requires a host restart before reopening this endpoint.
/// Partition cancellation is cooperative; application transactions and receipts must reject stale or repeated effects.
/// </remarks>
public class KafkaEndpoint(
    KafkaOptions metadata,
    ILogger<KafkaEndpoint> logger,
    IKafkaDataChannelClientFactory? clients = null,
    KafkaRuntimeBindings? runtimeBindings = null) : CommunicationEndpointBase<KafkaInboundMessage, KafkaOutboundMessage>, IChannelIngress, IChannelOutput, IDataChannelEndpointStatusSource
{
    bool? IChannelOutput.IsOutputAvailable { get { lock (_sendGate) return _acceptingSends && _producer is not null; } }

    private readonly IKafkaDataChannelClientFactory _clients = clients ?? new KafkaDataChannelClientFactory();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _sendGate = new();
    private readonly HashSet<Task> _sends = [];
    private IProducer<byte[], byte[]>? _producer;
    private KafkaConsumerEngine? _consumer;
    private IDisposable? _binding;
    private AggregateException? _cleanupFailure;
    private bool _acceptingSends;

    /// <inheritdoc />
    protected override async Task WriteAsync(KafkaOutboundMessage message, ChannelWriteContext data)
    {
        Task send;
        lock (_sendGate)
        {
            if (!_acceptingSends || _producer is null)
                throw new InvalidOperationException("The Kafka endpoint is not initialized for output.");
            send = ProduceAsync(_producer, message, data);
            _sends.Add(send);
        }
        try { await send; }
        finally { lock (_sendGate) _sends.Remove(send); }
    }

    private async Task ProduceAsync(IProducer<byte[], byte[]> producer, KafkaOutboundMessage publication, ChannelWriteContext data)
    {
        data.CancellationToken.ThrowIfCancellationRequested();
        var message = new Message<byte[], byte[]>
        {
            Key = GetWireBytes(publication.Key)!,
            Value = GetWireBytes(publication.Value)!,
            Headers = new Headers()
        };
        foreach (var header in publication.Headers ?? [])
            message.Headers.Add(header.Key, header.Value?.ToArray());
        data.BeginWrite();
        var delivery = await producer.ProduceAsync(metadata.Topic!, message, data.CancellationToken);
        if (delivery.Status == PersistenceStatus.Persisted) data.CompleteWrite();
        data.CancellationToken.ThrowIfCancellationRequested();
        if (delivery.Status != PersistenceStatus.Persisted)
            throw new IOException("Kafka did not confirm persistence of the output record.");
    }

    private static byte[]? GetWireBytes(ReadOnlyMemory<byte>? value)
    {
        if (value is not { } bytes) return null;
        if (MemoryMarshal.TryGetArray(bytes, out var segment) && segment is { Array: { } array, Offset: 0 } && segment.Count == array.Length)
            return array;
        return bytes.ToArray();
    }

    /// <inheritdoc />
    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
            cancellationToken.ThrowIfCancellationRequested();
            metadata.EnrichOrValidate();
            try
            {
                var hasOutput = metadata.Direction is ConnectionDirection.Output or ConnectionDirection.InputAndOutput;
                if (hasOutput || metadata.Direction == ConnectionDirection.Input && metadata.ProcessingFailureAction == KafkaFailureAction.DeadLetter)
                {
                    _producer = _clients.CreateProducer(KafkaClientConfiguration.Producer(metadata), hasOutput ? metadata.Partitioner : null);
                    lock (_sendGate) _acceptingSends = hasOutput;
                }
                if (metadata.Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput)
                {
                    var settings = new KafkaConsumerSettings(metadata.Topic!, metadata.ConsumerGroupId)
                    {
                        MaxConcurrentPartitions = metadata.MaxConcurrentPartitions,
                        MaxBufferedMessages = metadata.MaxBufferedMessages,
                        MaxBufferedBytes = metadata.MaxBufferedBytes,
                        CommitBatchSize = metadata.CommitBatchSize,
                        CommitInterval = metadata.CommitInterval,
                        MaxUncommittedMessages = metadata.MaxUncommittedMessages,
                        ProcessingMaxAttempts = metadata.ProcessingMaxAttempts,
                        ProcessingFailureAction = metadata.ProcessingFailureAction,
                        DeadLetterTopic = metadata.DeadLetterTopic,
                        RetryDelay = metadata.RetryDelay,
                        ConsumerMaxPollInterval = metadata.ConsumerMaxPollInterval,
                    };
                    var configuration = KafkaClientConfiguration.Consumer(metadata);
                    _consumer = new KafkaConsumerEngine(settings,
                        callbacks => _clients.CreateConsumer(new ConsumerConfig(configuration), callbacks), _producer,
                        (records, token) => DeliverAsync(records[0], token),
                        () => Pipe.IsIngressClosed, ReportFailure, snapshot => Pipe.IsNotAvailable = !snapshot.IsAvailable,
                        reportDisposition: message => logger.LogWarning("Kafka disposition on {ChannelId} {ChannelInstanceId}. {Disposition}",
                            Pipe.Id, Pipe.InstanceId, message));
                    await _consumer.StartAsync(cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (metadata.Direction is not ConnectionDirection.None)
                    _binding = runtimeBindings?.Register(new(metadata.ClusterId, metadata.BootstrapServers,
                        metadata.SecurityProtocol.ToString(), metadata.Topic!, _consumer is null ? null : metadata.ConsumerGroupId, Pipe.Id));
            }
            catch
            {
                try { await StopCoreAsync(); }
                catch (Exception cleanupFailure) { ReportFailure(cleanupFailure, "Kafka initialization rollback failed."); }
                throw;
            }
        }
        finally { _lifecycle.Release(); }
    }

    private async Task<KafkaDeliveryPrefix> DeliverAsync(ConsumeResult<byte[], byte[]> record, CancellationToken cancellationToken)
    {
        KafkaInboundMessage message;
        try
        {
            if (record.Message is null) throw new InvalidDataException("Kafka supplied a record without a message.");
            var value = record.Message.Value;
            var envelope = new KafkaMessageMetadata(
                record.Topic, record.Partition.Value, record.Offset.Value, record.Message.Key?.ToArray(),
                Array.AsReadOnly(record.Message.Headers?.Select(header => new KafkaMessageHeader(header.Key, header.GetValueBytes()?.ToArray())).ToArray() ?? []),
                record.Message.Timestamp);
            message = new KafkaInboundMessage(value is null ? (ReadOnlyMemory<byte>?)null : value.AsMemory(), envelope);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Kafka decoding failed at {Offset} on {ChannelId} {ChannelInstanceId}.",
                record.TopicPartitionOffset, Pipe.Id, Pipe.InstanceId);
            throw;
        }
        var result = await DeliverMessageAsync(message, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new(1, result.ReasonCode is null ? 0 : 1);
    }

    /// <inheritdoc />
    public Task DrainIngressAsync(CancellationToken deadline) => _consumer?.StopAsync(deadline) ?? Task.CompletedTask;

    /// <inheritdoc />
    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        // Teardown must finish even if the caller stops waiting; releasing local endpoints early abandons live work.
        await _lifecycle.WaitAsync(CancellationToken.None);
        try { await StopCoreAsync(); }
        finally { _lifecycle.Release(); }
    }

    private async Task StopCoreAsync()
    {
        if (_cleanupFailure is not null) throw _cleanupFailure;
        Task[] sends;
        lock (_sendGate)
        {
            _acceptingSends = false;
            sends = _sends.ToArray();
        }
        List<Exception>? failures = null;
        if (_consumer is { } consumer)
        {
            try
            {
                await consumer.StopAsync();
                _consumer = null;
            }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        // Already-faulted publication tasks belong to their callers. Await all operations before releasing the producer.
        try { await Task.WhenAll(sends); }
        catch { }
        if (_producer is { } producer)
        {
            try
            {
                if (producer.Flush(metadata.ProducerShutdownTimeout) != 0)
                    throw new TimeoutException("Kafka producer still has outstanding deliveries after its shutdown deadline.");
            }
            catch (Exception exception) { (failures ??= []).Add(exception); }
            try
            {
                producer.Dispose();
                _producer = null;
            }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }
        _binding?.Dispose();
        _binding = null;
        if (failures is null) return;
        if (_consumer is null && _producer is null)
            throw new AggregateException("Kafka endpoint cleanup failed.", failures);

        // Native disposal is one-shot. A repeated call cannot establish that the old client was released.
        _cleanupFailure = new AggregateException(
            "Kafka client release could not be confirmed. Restart the host before reopening the channel.", failures);
        throw _cleanupFailure;
    }

    private void ReportFailure(Exception exception, string message) =>
        logger.LogError(exception, "Kafka transport failure on {ChannelId} {ChannelInstanceId}. {Failure}", Pipe.Id, Pipe.InstanceId, message);

    /// <summary>Latest consumer progress, or null when input is not running.</summary>
    public KafkaConsumerSnapshot? ConsumerSnapshot => _consumer?.Snapshot;

    /// <inheritdoc />
    public IDataChannelEndpointStatus GetStatus() => new KafkaEndpointMetadata(metadata, ConsumerSnapshot);

}

internal sealed record KafkaEndpointMetadata(KafkaOptions Options, KafkaConsumerSnapshot? Consumer) : IDataChannelEndpointStatus
{
    ConnectionDirection IDataChannelEndpointStatus.Direction => Options.Direction;
    public EndpointTransportInfo Transport => new("Kafka", Options.ClusterId, Options.Topic,
        Options.Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput ? Options.ConsumerGroupId : null,
        Options.Partitioner?.Method.Name);
    PartitionedInputStatus? IDataChannelEndpointStatus.InputStatus
    {
        get
        {
            if (Options.Direction is not (ConnectionDirection.Input or ConnectionDirection.InputAndOutput)) return null;
            var disposition = Options.ProcessingFailureAction switch
            {
                KafkaFailureAction.Block => InputFailureDisposition.Block,
                KafkaFailureAction.LogAndSkip => InputFailureDisposition.LogAndSkip,
                KafkaFailureAction.DeadLetter => InputFailureDisposition.DeadLetter,
                _ => throw new ArgumentOutOfRangeException(nameof(Options.ProcessingFailureAction))
            };
            var progress = Consumer is null ? null : new InputDeliveryProgress(Consumer.ProcessedMessages, Consumer.SkippedMessages,
                Consumer.DeadLetteredMessages, Consumer.BlockedPartitions.Select(blocked =>
                    new BlockedInputPartition(blocked.Topic, blocked.Partition, blocked.Offset, blocked.Reason)).ToArray())
            {
                FilteredMessages = Consumer.FilteredMessages,
                State = Consumer.State.ToString(), AssignedPartitions = Consumer.AssignedPartitions, PausedPartitions = Consumer.PausedPartitions,
                BackpressurePausedPartitions = Consumer.BackpressurePausedPartitions, ActiveWorkers = Consumer.ActiveWorkers,
                BufferedMessages = Consumer.BufferedMessages, BufferedBytes = Consumer.BufferedBytes, ReceivedMessages = Consumer.ReceivedMessages,
                CommittedMessages = Consumer.CommittedMessages, UncommittedMessages = Consumer.UncommittedMessages, LastCommitError = Consumer.LastCommitError
            };
            return new(disposition, Options.ProcessingMaxAttempts, Options.DeadLetterTopic, progress)
            {
                Limits = new(Options.MaxConcurrentPartitions, Options.MaxBufferedMessages, Options.MaxBufferedBytes,
                    Options.MaxUncommittedMessages, Options.CommitBatchSize, Options.CommitInterval, Options.ConsumerFetchMaxBytes,
                    Options.ConsumerReceiveMessageMaxBytes)
            };
        }
    }
}
