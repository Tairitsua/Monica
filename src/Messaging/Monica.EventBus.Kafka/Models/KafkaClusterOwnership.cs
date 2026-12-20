namespace Monica.EventBus.Kafka.Models;

/// <summary>Source of the effective configuration for a Kafka cluster identity.</summary>
public enum KafkaClusterOwnership
{
    /// <summary>Stored in the managed cluster list.</summary>
    Managed,
    /// <summary>Declared by the host and read-only in the console.</summary>
    ModuleConfig,
    /// <summary>Owns the host's EventBus transport and cannot be changed from the console.</summary>
    RuntimeOwned
}
