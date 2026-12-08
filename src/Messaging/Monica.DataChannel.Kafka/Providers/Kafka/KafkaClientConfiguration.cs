using Confluent.Kafka;
using Monica.Kafka;

namespace Monica.DataChannel.Providers.Kafka;

internal static class KafkaClientConfiguration
{
    internal static ProducerConfig Producer(KafkaOptions options)
    {
        var config = new ProducerConfig
        {
            EnableIdempotence = true,
            Acks = Acks.All,
            MessageMaxBytes = options.ProducerMessageMaxBytes,
            MessageTimeoutMs = (int)options.ProducerDeliveryTimeout.TotalMilliseconds
        };
        ApplyConnection(config, options);
        return config;
    }

    internal static ConsumerConfig Consumer(KafkaOptions options)
    {
        var config = new ConsumerConfig
        {
            GroupId = options.ConsumerGroupId,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = options.AutoOffsetReset,
            MaxPollIntervalMs = (int)options.ConsumerMaxPollInterval.TotalMilliseconds,
            SessionTimeoutMs = (int)options.ConsumerSessionTimeout.TotalMilliseconds,
            QueuedMaxMessagesKbytes = options.ConsumerQueuedMaxMessagesKbytes
        };
        config.ConfigureFetchLimits(options.ConsumerFetchMessageMaxBytes, options.ConsumerFetchMaxBytes, options.ConsumerReceiveMessageMaxBytes);
        ApplyConnection(config, options);
        return config;
    }

    private static void ApplyConnection(ClientConfig config, KafkaOptions options)
    {
        var usesSasl = options.SecurityProtocol is SecurityProtocol.SaslPlaintext or SecurityProtocol.SaslSsl;
        new KafkaClusterConfig
        {
            BootstrapServers = options.BootstrapServers,
            SecurityProtocol = options.SecurityProtocol.ToString(),
            SaslMechanism = usesSasl ? options.SaslMechanism.ToString() : null,
            SaslUsername = usesSasl ? options.Username : null,
            SaslPassword = usesSasl ? options.Password : null,
            SslCaLocation = options.SslCaLocation
        }.ConfigureConnection(config, options.ClientId);
    }
}
