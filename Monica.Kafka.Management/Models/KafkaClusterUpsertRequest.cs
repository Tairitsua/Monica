using Monica.Kafka;

namespace Monica.EventBus.Kafka.Models;

/// <summary>
/// Request used to create or update a Kafka cluster from the console.
/// </summary>
public sealed class KafkaClusterUpsertRequest
{
    /// <summary>
    /// Cluster configuration to save.
    /// </summary>
    public KafkaClusterConfig Cluster { get; set; } = new();
}
