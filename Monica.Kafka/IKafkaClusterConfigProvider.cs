namespace Monica.Kafka;

/// <summary>
/// Resolves the default Kafka cluster contributed by a native transport.
/// </summary>
public interface IKafkaClusterConfigProvider
{
    /// <summary>
    /// Gets the configured runtime cluster.
    /// </summary>
    /// <returns>A normalized copy of the runtime cluster configuration.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no runtime cluster is configured.</exception>
    KafkaClusterConfig GetCluster();
}
