namespace Monica.Modules;

/// <summary>Operational permissions for Kafka.</summary>
public static class KafkaPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Kafka";

    /// <summary>Read cluster, topic, message, consumer and performance evidence.</summary>
    public const string View = "Kafka.View";

    /// <summary>Test connectivity to configured brokers.</summary>
    public const string Probe = "Kafka.Probe";

    /// <summary>Change clusters, topic definitions, retention, partitions or message history.</summary>
    public const string Manage = "Kafka.Manage";
}
