using Apache.NMS;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Providers.ActiveMQ;

/// <summary>Owns an OpenWire connection and awaits each text delivery before automatic acknowledgement.</summary>
public class ActiveMqEndpoint(ActiveMqOptions metadata, ILogger<ActiveMqEndpoint> logger)
    : CommunicationEndpointBase<ActiveMqOptions>(metadata), IChannelIngress, IChannelOutput
{
    bool? IChannelOutput.IsOutputAvailable => _producer is not null && _outputSession is not null;

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly Func<Task<IConnection>>? _connect;
    private IConnection? _connection;
    private ISession? _outputSession;
    private IMessageProducer? _producer;
    private CancellationTokenSource? _receiving;

    internal ActiveMqEndpoint(ActiveMqOptions metadata, ILogger<ActiveMqEndpoint> logger, Func<Task<IConnection>> connect)
        : this(metadata, logger) => _connect = connect;

    public override async Task ReceiveDataAsync(ChannelDataContext data)
    {
        await _sending.WaitAsync(data.CancellationToken);
        try
        {
            if (_producer is null || _outputSession is null)
                throw new InvalidOperationException("The ActiveMQ endpoint is not open for output.");
            var message = await _outputSession.CreateTextMessageAsync(data.Data?.ToString());
            message.Properties.SetString("Type", data.DataType?.Name);
            data.BeginWrite();
            await _producer.SendAsync(message);
            data.CompleteWrite();
        }
        finally { _sending.Release(); }
    }

    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        Metadata.EnrichOrValidate();
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            await CloseAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await OpenAsync(cancellationToken);
        }
        finally { _lifecycle.Release(); }
    }

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        try
        {
            _connection = _connect is null
                ? await new NMSConnectionFactory(Metadata.BrokerUri).CreateConnectionAsync(Metadata.AccessKey, Metadata.SecretKey)
                : await _connect();
            if (!string.IsNullOrWhiteSpace(Metadata.ClientId)) _connection.ClientId = Metadata.ClientId;
            if (Metadata.Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput)
            {
                var session = await _connection.CreateSessionAsync(AcknowledgementMode.AutoAcknowledge);
                _receiving = new CancellationTokenSource();
                var receiving = _receiving.Token;
                async Task Receive(IMessage message, CancellationToken _)
                {
                    receiving.ThrowIfCancellationRequested();
                    ChannelDataContext context;
                    try
                    {
                        if (message is not ITextMessage text)
                            throw new InvalidDataException($"ActiveMQ text input received {message.GetType().Name}.");
                        context = CreateData(text.Text);
                    }
                    catch (Exception error)
                    {
                        logger.LogError(error, "ActiveMQ decoding failed on {ChannelId} {ChannelInstanceId}.", Pipe.Id, Pipe.InstanceId);
                        throw;
                    }
                    context.CancellationToken = receiving;
                    await SendDataAsync(context);
                }

                if (!string.IsNullOrEmpty(Metadata.QueueName))
                {
                    var queue = await session.GetQueueAsync(Metadata.QueueName);
                    var consumer = await session.CreateConsumerAsync(queue, null, false);
                    consumer.AsyncListener += Receive;
                }
                if (!string.IsNullOrEmpty(Metadata.TopicName))
                {
                    var topic = await session.GetTopicAsync(Metadata.TopicName);
                    var consumer = await session.CreateDurableConsumerAsync(topic, Metadata.SubscriptionName, null, false);
                    consumer.AsyncListener += Receive;
                }
            }
            if (Metadata.Direction is ConnectionDirection.Output or ConnectionDirection.InputAndOutput)
            {
                // NMS dispatches listeners on the input session while callers can send independently.
                var session = await _connection.CreateSessionAsync(AcknowledgementMode.AutoAcknowledge);
                var queue = await session.GetQueueAsync(Metadata.QueueName);
                var producer = await session.CreateProducerAsync(queue);
                producer.DeliveryMode = MsgDeliveryMode.NonPersistent;
                _outputSession = session;
                _producer = producer;
            }
            cancellationToken.ThrowIfCancellationRequested();
            await _connection.StartAsync();
        }
        catch (Exception failure)
        {
            try { await CloseAsync(); }
            catch (Exception cleanup)
            {
                var combined = new AggregateException(failure, cleanup);
                if (failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(combined.Message, combined, cancellationToken);
                throw combined;
            }
            throw;
        }
    }

    /// <inheritdoc />
    public Task DrainIngressAsync(CancellationToken deadline)
    {
        if (_connection is not { } connection || _receiving is null) return Task.CompletedTask;
        // OpenWire's StopAsync joins the dispatch runner synchronously. Schedule both bridge sides
        // independently so a listener can finish its target send and the provider can acknowledge it.
        return Task.Run(connection.StopAsync);
    }

    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync();
        try { await CloseAsync(); }
        finally { _lifecycle.Release(); }
    }

    private async Task CloseAsync()
    {
        using var receiving = _receiving;
        _receiving = null;
        Exception? cancellationFailure = null;
        try { if (receiving is not null) await receiving.CancelAsync(); }
        catch (Exception failure) { cancellationFailure = failure; }
        await _sending.WaitAsync();
        try { _producer = null; _outputSession = null; }
        finally { _sending.Release(); }
        if (_connection is { } connection)
        {
            // The connection owns both sessions. A propagated close error leaves it pending for retry.
            try { await connection.CloseAsync(); }
            catch (Exception failure) when (cancellationFailure is not null)
            {
                throw new AggregateException(cancellationFailure, failure);
            }
            _connection = null;
        }
        if (cancellationFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cancellationFailure);
    }

    public override ConnectionDirection SupportedConnectionDirection() => ConnectionDirection.InputAndOutput;
}
