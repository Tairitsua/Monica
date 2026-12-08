namespace Monica.EventBus.Kafka.Models;

/// <summary>Source of the effective configuration for a Kafka cluster identity.</summary>
public enum KafkaClusterOwnership
{
    /// <summary>Saved through the console repository.</summary>
    ConsoleManaged,
    /// <summary>Declared by the host as a console cluster. Saving from the console creates an override.</summary>
    ModuleConfig,
    /// <summary>Owns the host's EventBus transport and cannot be changed from the console.</summary>
    RuntimeOwned
}
