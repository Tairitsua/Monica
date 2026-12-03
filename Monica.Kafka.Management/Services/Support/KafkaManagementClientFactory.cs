using Confluent.Kafka;
using Monica.EventBus.Kafka.Models;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Services.Support;

/// <summary>
/// Builds Confluent Kafka client configuration from Monica Kafka cluster models.
/// </summary>
internal static class KafkaManagementClientFactory
{

    public static AdminClientConfig BuildAdminConfig(KafkaClusterConfig cluster, ModuleKafkaManagementOption option)
    {
        var config = new AdminClientConfig();
        cluster.ConfigureClient(config, option.ClientId, option.AdminRequestTimeout, option.ConnectionSetupTimeout);
        return config;
    }

    public static ConsumerConfig BuildReadOnlyConsumerConfig(KafkaClusterConfig cluster, ModuleKafkaManagementOption option, string serviceKey)
    {
        var config = new ConsumerConfig
        {
            GroupId = $"{option.ClientId}.{serviceKey}-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Latest,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AllowAutoCreateTopics = false
        };
        cluster.ConfigureClient(config, option.ClientId, option.AdminRequestTimeout, option.ConnectionSetupTimeout);
        return config;
    }

    public static ConsumerConfig BuildOffsetQueryConsumerConfig(
        KafkaClusterConfig cluster,
        ModuleKafkaManagementOption option,
        string groupId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        var config = new ConsumerConfig
        {
            GroupId = groupId.Trim(),
            AutoOffsetReset = AutoOffsetReset.Latest,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AllowAutoCreateTopics = false
        };
        cluster.ConfigureClient(config, option.ClientId, option.AdminRequestTimeout, option.ConnectionSetupTimeout);
        return config;
    }

}
