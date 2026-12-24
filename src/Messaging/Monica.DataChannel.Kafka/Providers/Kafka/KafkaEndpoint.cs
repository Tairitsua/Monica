using System.Text;
using System.Runtime.InteropServices;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Monica.Kafka;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Abstractions.Partitioning;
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
    IDataChannelPartitionKeyResolver? partitionKeyResolver = null,
    KafkaRuntimeBindings? runtimeBindings = null) : CommunicationEndpointBase<KafkaOptions>(metadata), IChannelIngress, IChannelOutput, IDataChannelEndpointStatusSource
{
    bool? IChannelOutput.IsOutputAvailable { get { lock (_sendGate) return _acceptingSends && _producer is not null; } }

    private readonly IKafkaDataChannelClientFactory _clients = clients ?? new KafkaDataChannelClientFactory();
    private static readonly UTF8Encoding UTF8 = new(false, true);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _sendGate = new();
    private readonly HashSet<Task> _sends = [];
    private IProducer<byte[], byte[]>? _producer;
    private KafkaConsumerEngine? _consumer;
    private IDisposable? _binding;
    private AggregateException? _cleanupFailure;
    private bool _acceptingSends;

    /// <inheritdoc />
    public override async Task ReceiveDataAsync(ChannelDataContext data)
    {
        Task send;
        lock (_sendGate)
        {
            if (!_acceptingSends || _producer is null)
                throw new InvalidOperationException("The Kafka endpoint is not initialized for output.");
            send = ProduceAsync(_producer, data);
            _sends.Add(send);
        }
        try { await send; }
        finally { lock (_sendGate) _sends.Remove(send); }
    }

    private async Task ProduceAsync(IProducer<byte[], byte[]> producer, ChannelDataContext data)
    {
        var token = data.CancellationToken;
        token.ThrowIfCancellationRequested();
        if (data.Data is KafkaOutboundMessage publication)
        {
            var wire = new Message<byte[], byte[]>
            {
                Key = GetWireBytes(publication.Key)!,
                Value = GetWireBytes(publication.Value)!,
                Headers = new Headers()
            };
            foreach (var header in publication.Headers ?? [])
                wire.Headers.Add(header.Key, header.Value?.ToArray());
            await PublishAsync(producer, wire, data);
            return;
        }
        var entries = (IDictionary<string, object?>)data.Metadata;
        byte[]? key;
        if (entries.TryGetValue(KafkaMessageMetadata.OUTPUT_KEY_METADATA_KEY, out var explicitKey))
            key = Encode(explicitKey, allowNull: true);
        else if (partitionKeyResolver is not null)
        {
            // Application ordering policies inspect the original envelope before payload encoding.
            var resolved = await partitionKeyResolver.ResolvePartitionKeyAsync(data, token);
            key = string.IsNullOrWhiteSpace(resolved) ? null : UTF8.GetBytes(resolved);
        }
        else key = UTF8.GetBytes(data.DataType?.Name ?? "default");
        token.ThrowIfCancellationRequested();
        var headers = new Headers();
        if (entries.TryGetValue(KafkaMessageMetadata.OUTPUT_HEADERS_METADATA_KEY, out var rawHeaders))
        {
            if (rawHeaders is not IEnumerable<KafkaMessageHeader> outputHeaders)
                throw new ArgumentException("Kafka.Headers must contain KafkaMessageHeader values.");
            foreach (var header in outputHeaders)
                headers.Add(header.Key, header.Value?.ToArray());
        }
        else headers.Add("Type", UTF8.GetBytes(data.DataType?.Name ?? "unknown"));
        var message = new Message<byte[], byte[]>
        {
            Key = key!,
            Value = Encode(data.Data, allowNull: true)!,
            Headers = headers
        };
        await PublishAsync(producer, message, data);
    }

    private async Task PublishAsync(IProducer<byte[], byte[]> producer, Message<byte[], byte[]> message, ChannelDataContext data)
    {
        data.BeginWrite();
        var delivery = await producer.ProduceAsync(Metadata.Topic!, message, data.CancellationToken);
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

    private static byte[]? Encode(object? value, bool allowNull) => value switch
    {
        null when allowNull => null,
        string text => UTF8.GetBytes(text),
        byte[] bytes => bytes.ToArray(),
        ReadOnlyMemory<byte> bytes => bytes.ToArray(),
        Memory<byte> bytes => bytes.ToArray(),
        _ => throw new ArgumentException("Kafka payloads and keys must be explicit UTF-8 strings or bytes.")
    };

    /// <inheritdoc />
    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
            cancellationToken.ThrowIfCancellationRequested();
            Metadata.EnrichOrValidate();
            try
            {
                var hasOutput = Metadata.Direction is ConnectionDirection.Output or ConnectionDirection.InputAndOutput;
                if (hasOutput || Metadata.Direction == ConnectionDirection.Input && Metadata.ProcessingFailureAction == KafkaFailureAction.DeadLetter)
                {
                    _producer = _clients.CreateProducer(KafkaClientConfiguration.Producer(Metadata), hasOutput ? Metadata.Partitioner : null);
                    lock (_sendGate) _acceptingSends = hasOutput;
                }
                if (Metadata.Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput)
                {
                    var settings = new KafkaConsumerSettings(Metadata.Topic!, Metadata.ConsumerGroupId)
                    {
                        MaxConcurrentPartitions = Metadata.MaxConcurrentPartitions,
                        MaxBufferedMessages = Metadata.MaxBufferedMessages,
                        MaxBufferedBytes = Metadata.MaxBufferedBytes,
                        CommitBatchSize = Metadata.CommitBatchSize,
                        CommitInterval = Metadata.CommitInterval,
                        MaxUncommittedMessages = Metadata.MaxUncommittedMessages,
                        ProcessingMaxAttempts = Metadata.ProcessingMaxAttempts,
                        ProcessingFailureAction = Metadata.ProcessingFailureAction,
                        DeadLetterTopic = Metadata.DeadLetterTopic,
                        RetryDelay = Metadata.RetryDelay,
                        ConsumerMaxPollInterval = Metadata.ConsumerMaxPollInterval,
                    };
                    var configuration = KafkaClientConfiguration.Consumer(Metadata);
                    _consumer = new KafkaConsumerEngine(settings,
                        callbacks => _clients.CreateConsumer(new ConsumerConfig(configuration), callbacks), _producer,
                        (records, token) => DeliverAsync(records[0], token),
                        () => Pipe.IsIngressClosed, ReportFailure, snapshot => Pipe.IsNotAvailable = !snapshot.IsAvailable,
                        reportDisposition: message => logger.LogWarning("Kafka disposition on {ChannelId} {ChannelInstanceId}. {Disposition}",
                            Pipe.Id, Pipe.InstanceId, message));
                    await _consumer.StartAsync(cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (Metadata.Direction is not ConnectionDirection.None)
                    _binding = runtimeBindings?.Register(new(Metadata.ClusterId, Metadata.BootstrapServers,
                        Metadata.SecurityProtocol.ToString(), Metadata.Topic!, _consumer is null ? null : Metadata.ConsumerGroupId, Pipe.Id));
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
        ChannelDataContext context;
        try
        {
            if (record.Message is null) throw new InvalidDataException("Kafka supplied a record without a message.");
            var value = record.Message.Value;
            var metadata = new KafkaMessageMetadata(
                record.Topic, record.Partition.Value, record.Offset.Value, record.Message.Key?.ToArray(),
                Array.AsReadOnly(record.Message.Headers?.Select(header => new KafkaMessageHeader(header.Key, header.GetValueBytes()?.ToArray())).ToArray() ?? []),
                record.Message.Timestamp);
            object? payload = Pipe.UsesTypedMessages
                ? new KafkaInboundMessage(value is null ? (ReadOnlyMemory<byte>?)null : value.AsMemory(), metadata)
                : value is null ? null : Metadata.InputPayloadFormat == KafkaInputPayloadFormat.RawBytes
                    ? value.ToArray() : UTF8.GetString(value);
            context = CreateData(payload);
            context.CancellationToken = cancellationToken;
            if (!Pipe.UsesTypedMessages) ((IDictionary<string, object?>)context.Metadata)[KafkaMessageMetadata.METADATA_KEY] = metadata;
        }
        catch (Exception error)
        {
            logger.LogError(error, "Kafka decoding failed at {Offset} on {ChannelId} {ChannelInstanceId}.",
                record.TopicPartitionOffset, Pipe.Id, Pipe.InstanceId);
            throw;
        }
        await SendDataAsync(context);
        cancellationToken.ThrowIfCancellationRequested();
        return new(1, context.FilterReason is null ? 0 : 1);
    }

    /// <inheritdoc />
    public Task DrainIngressAsync(CancellationToken deadline) => _consumer?.StopAsync(deadline) ?? Task.CompletedTask;

    /// <inheritdoc />
    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        // Teardown must finish even if the caller stops waiting; releasing inner endpoints early abandons live work.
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
                if (producer.Flush(Metadata.ProducerShutdownTimeout) != 0)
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

    /// <summary>Returns safe configuration and detached input state, including paused and blocked counts.</summary>
    public override dynamic GetMetadata() => GetStatus();

    /// <inheritdoc />
    public IDataChannelEndpointStatus GetStatus() => new KafkaEndpointMetadata(Metadata, _consumer?.Snapshot);

    /// <inheritdoc />
    public override ConnectionDirection SupportedConnectionDirection() => ConnectionDirection.InputAndOutput;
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
