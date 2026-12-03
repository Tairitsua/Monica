using Confluent.Kafka;
using Monica.EventBus.Kafka.Models;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Services.Support;

/// <summary>
/// Builds Confluent Kafka client configuration from Monica Kafka cluster models.
/// </summary>
internal static class KafkaClientConfigFactory
{
    private const int MINIMUM_KAFKA_TIMEOUT_MS = 1_000;

    public static ProducerConfig BuildProducerConfig(KafkaClusterConfig cluster, ModuleEventBusKafkaOption option)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(option.ProducerMessageMaxBytes, 1);
        var config = new ProducerConfig
        {
            Acks = Acks.All,
            EnableIdempotence = true,
            MessageMaxBytes = option.ProducerMessageMaxBytes,
            MessageTimeoutMs = RequireTimeoutMilliseconds(option.ProducerDeliveryTimeout,
                nameof(option.ProducerDeliveryTimeout))
        };
        cluster.ConfigureClient(config, option.ClientId, option.AdminRequestTimeout, option.ConnectionSetupTimeout);
        return config;
    }

    public static ConsumerConfig BuildConsumerConfig(KafkaClusterConfig cluster, ModuleEventBusKafkaOption option,
        string? serviceKey, string? workloadOwner = null, Guid? receiverInstanceId = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(option.ConsumerFetchMessageMaxBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(option.ConsumerFetchMaxBytes, 1);
        if (!Enum.IsDefined(option.AutoOffsetReset))
        {
            throw new ArgumentOutOfRangeException(nameof(option.AutoOffsetReset), option.AutoOffsetReset,
                "The native Kafka offset reset policy is invalid.");
        }

        var sessionTimeoutMs = RequireTimeoutMilliseconds(option.ConsumerSessionTimeout,
            nameof(option.ConsumerSessionTimeout));
        var maxPollIntervalMs = RequireTimeoutMilliseconds(option.ConsumerMaxPollInterval,
            nameof(option.ConsumerMaxPollInterval));
        if (maxPollIntervalMs < sessionTimeoutMs)
        {
            throw new ArgumentException("The Kafka consumer maximum poll interval must be at least its session timeout.",
                nameof(option.ConsumerMaxPollInterval));
        }

        var config = new ConsumerConfig
        {
            GroupId = BuildConsumerGroupId(option, serviceKey, workloadOwner, receiverInstanceId),
            AutoOffsetReset = receiverInstanceId.HasValue ? AutoOffsetReset.Latest : option.AutoOffsetReset,
            MaxPartitionFetchBytes = option.ConsumerFetchMessageMaxBytes,
            FetchMaxBytes = option.ConsumerFetchMaxBytes,
            SessionTimeoutMs = sessionTimeoutMs,
            MaxPollIntervalMs = maxPollIntervalMs,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false
        };
        cluster.ConfigureClient(config, option.ClientId, option.AdminRequestTimeout, option.ConnectionSetupTimeout);
        return config;
    }

    internal static string BuildConsumerGroupId(ModuleEventBusKafkaOption option, string? serviceKey,
        string? workloadOwner = null, Guid? receiverInstanceId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(option.ConsumerGroupId);
        if (workloadOwner?.Split('.').Contains("bus", StringComparer.Ordinal) == true)
            throw new ArgumentException("The workload owner cannot contain the reserved 'bus' segment.", nameof(workloadOwner));
        var group = string.IsNullOrWhiteSpace(workloadOwner)
            ? $"{option.ConsumerGroupId.Trim()}.default"
            : $"{option.ConsumerGroupId.Trim()}.owner.{Uri.EscapeDataString(workloadOwner)}";
        if (!string.IsNullOrWhiteSpace(serviceKey))
            group += $".bus.{Uri.EscapeDataString(serviceKey)}";
        return receiverInstanceId is { } instanceId ? $"{group}.instance.{instanceId:N}" : group;
    }

    private static int RequireTimeoutMilliseconds(TimeSpan timeout, string parameterName)
    {
        if (timeout.TotalMilliseconds is < MINIMUM_KAFKA_TIMEOUT_MS or > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(parameterName, timeout,
                "Kafka delivery and consumer timeouts must be between one second and Int32.MaxValue milliseconds.");
        }

        return (int)timeout.TotalMilliseconds;
    }

}
