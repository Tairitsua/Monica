using System.ComponentModel.DataAnnotations;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.Modularity.Annotations;
using Monica.Kafka;

namespace Monica.EventBus.Kafka.Configurations;

/// <summary>
/// Manages additional console connections, independently of the startup-owned EventBus transport.
/// A host may derive a type with its own configuration identity and metadata.
/// </summary>
[ExcludeFromBusinessTypeDiscovery]
[Configuration("Kafka:Clusters", DefinitionKey = "Monica.Kafka.Clusters", DisplayName = "Kafka console clusters",
    ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
public class OptionsKafkaClusters
{
    /// <summary>Editable connections. Each ID must be unique and distinct from host and transport IDs.</summary>
    public List<KafkaClusterSettings> KafkaClusterConfigs { get; set; } = [];
}

/// <summary>One connection in the managed console list. Includes only editable connection properties.</summary>
public sealed class KafkaClusterSettings : IValidatableObject
{
    private readonly DateTimeOffset _boundAt = DateTimeOffset.UtcNow;

    /// <summary>Stable identity used by per-item edits and history.</summary>
    [Required, OptionSetting(IsListItemKey = true)]
    public string ClusterId { get; set; } = "";

    /// <summary>Label shown in the console. Defaults to the ID.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>Comma-separated bootstrap endpoints for direct administration.</summary>
    public string BootstrapServers { get; set; } = "";

    /// <summary>Optional Kafka client identity.</summary>
    public string? ClientId { get; set; }

    /// <summary>Transport security protocol.</summary>
    public string? SecurityProtocol { get; set; }

    /// <summary>Optional SASL authentication mechanism.</summary>
    public string? SaslMechanism { get; set; }

    /// <summary>Private SASL user name.</summary>
    [OptionSetting(IsSensitive = true)]
    public string? SaslUsername { get; set; }

    /// <summary>Private SASL password. Whitespace is significant.</summary>
    [OptionSetting(IsSensitive = true)]
    public string? SaslPassword { get; set; }

    /// <summary>Optional path to the broker CA certificate.</summary>
    public string? SslCaLocation { get; set; }

    /// <summary>Optional JMX metrics endpoint.</summary>
    public string? JmxEndpoint { get; set; }

    /// <summary>External credentials disable direct administrative calls.</summary>
    public bool CredentialsManagedExternally { get; set; }

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ClusterId != ClusterId?.Trim())
            yield return new ValidationResult("The Kafka cluster ID must not have surrounding whitespace.", [nameof(ClusterId)]);
        if (!CredentialsManagedExternally && string.IsNullOrWhiteSpace(BootstrapServers))
            yield return new ValidationResult("Kafka bootstrap servers are required for direct access.", [nameof(BootstrapServers)]);
    }

    internal KafkaClusterConfig ToConnection() => new KafkaClusterConfig
    {
        ClusterId = ClusterId, DisplayName = DisplayName, BootstrapServers = BootstrapServers, ClientId = ClientId,
        SecurityProtocol = SecurityProtocol, SaslMechanism = SaslMechanism, SaslUsername = SaslUsername,
        SaslPassword = SaslPassword, SslCaLocation = SslCaLocation, JmxEndpoint = JmxEndpoint,
        CredentialsManagedExternally = CredentialsManagedExternally, UpdatedAt = _boundAt
    }.Normalize();

    internal static KafkaClusterSettings FromConnection(KafkaClusterConfig cluster) => new()
    {
        ClusterId = cluster.ClusterId, DisplayName = cluster.DisplayName, BootstrapServers = cluster.BootstrapServers,
        ClientId = cluster.ClientId, SecurityProtocol = cluster.SecurityProtocol, SaslMechanism = cluster.SaslMechanism,
        SaslUsername = cluster.SaslUsername, SaslPassword = cluster.SaslPassword, SslCaLocation = cluster.SslCaLocation,
        JmxEndpoint = cluster.JmxEndpoint, CredentialsManagedExternally = cluster.CredentialsManagedExternally
    };
}
