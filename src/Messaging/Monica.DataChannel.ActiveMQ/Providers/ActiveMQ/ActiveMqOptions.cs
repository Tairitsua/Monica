using Monica.DataChannel.Abstractions.Communication;

namespace Monica.DataChannel.Providers.ActiveMQ;

/// <summary>Configures an OpenWire text endpoint. Topic input uses a durable subscription.</summary>
public class ActiveMqOptions : TransportOptions<ActiveMqEndpoint, string, string>
{
    public required string BrokerUri { get; set; }
    public string TopicName { get; set; } = string.Empty;
    public string QueueName { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public string AccessKey { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>Durable topic subscription name. Defaults to <c>ActiveMqOptions</c>.
    /// Keep this name and <see cref="ClientId"/> stable across restarts.</summary>
    public string SubscriptionName { get; set; } = nameof(ActiveMqOptions);

    /// <summary>Stable broker client identity required for topic input, including duplex channels.
    /// Defaults to empty for queue-only and output-only endpoints. Concurrent clients need distinct IDs.</summary>
    public string ClientId { get; set; } = string.Empty;

    public ActiveMqOptions(ConnectionDirection direction = ConnectionDirection.Input)
    {
        Type = CommunicationType.MQ;
        Direction = direction;
    }

    /// <inheritdoc />
    public override void EnrichOrValidate()
    {
        if (!string.IsNullOrEmpty(TopicName) && Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput)
        {
            if (string.IsNullOrWhiteSpace(ClientId))
                throw new ArgumentException("Durable ActiveMQ topic input requires a stable client ID across restarts.", nameof(ClientId));
            if (string.IsNullOrWhiteSpace(SubscriptionName))
                throw new ArgumentException("Durable ActiveMQ topic input requires a stable subscription name.", nameof(SubscriptionName));
        }

        if (string.IsNullOrEmpty(QueueName) && Direction is ConnectionDirection.Output or ConnectionDirection.InputAndOutput)
            throw new ArgumentException("ActiveMQ output requires a queue name.", nameof(QueueName));
    }
}
