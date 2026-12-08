using Confluent.Kafka;

namespace Monica.Kafka;

/// <summary>
/// Developer or runtime supplied Kafka cluster connection configuration.
/// </summary>
public sealed class KafkaClusterConfig
{
    /// <summary>
    /// Stable cluster identifier used by UI state, APIs, and persisted snapshots.
    /// </summary>
    public string ClusterId { get; set; } = string.Empty;

    /// <summary>
    /// Human-readable cluster name displayed in the Kafka console.
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Kafka bootstrap server list in the standard host:port comma-separated format.
    /// </summary>
    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>
    /// Optional Kafka client identifier used by admin, producer, and consumer clients.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>
    /// Optional Confluent Kafka security protocol name, such as Plaintext, SaslPlaintext, SaslSsl, or Ssl.
    /// </summary>
    public string? SecurityProtocol { get; set; }

    /// <summary>
    /// Optional SASL mechanism name, such as Plain, ScramSha256, or ScramSha512.
    /// </summary>
    public string? SaslMechanism { get; set; }

    /// <summary>
    /// Optional SASL user name. Leave empty when credentials are managed outside Monica.
    /// </summary>
    public string? SaslUsername { get; set; }

    /// <summary>
    /// Optional SASL password. Leave empty when credentials are managed outside Monica.
    /// Nonempty passwords retain their exact value, including leading, trailing, or embedded whitespace.
    /// </summary>
    public string? SaslPassword { get; set; }

    /// <summary>
    /// Optional CA certificate path used by SSL-enabled Kafka clusters.
    /// </summary>
    public string? SslCaLocation { get; set; }

    /// <summary>
    /// Optional JMX endpoint used for host-level metrics when available.
    /// </summary>
    public string? JmxEndpoint { get; set; }

    /// <summary>
    /// Whether broker credentials are intentionally stored outside Monica.
    /// </summary>
    public bool CredentialsManagedExternally { get; set; }

    /// <summary>
    /// UTC creation time for runtime-created cluster records.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// UTC update time for runtime-created cluster records.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Returns whether Monica has enough broker details to perform direct Kafka admin operations.
    /// </summary>
    public bool HasDirectKafkaAccess => !string.IsNullOrWhiteSpace(BootstrapServers) && !CredentialsManagedExternally;

    /// <summary>
    /// Normalizes defaults and trims user-provided values.
    /// </summary>
    /// <returns>The current configuration instance.</returns>
    public KafkaClusterConfig Normalize()
    {
        ClusterId = string.IsNullOrWhiteSpace(ClusterId)
            ? BuildClusterId(DisplayName, BootstrapServers)
            : ClusterId.Trim();
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? ClusterId : DisplayName.Trim();
        BootstrapServers = NormalizeRequired(BootstrapServers);
        ClientId = NormalizeOptional(ClientId);
        SecurityProtocol = NormalizeOptional(SecurityProtocol);
        SaslMechanism = NormalizeOptional(SaslMechanism);
        SaslUsername = NormalizeOptional(SaslUsername);
        SaslPassword = string.IsNullOrEmpty(SaslPassword) ? null : SaslPassword;
        SslCaLocation = NormalizeOptional(SslCaLocation);
        JmxEndpoint = NormalizeOptional(JmxEndpoint);
        return this;
    }

    /// <summary>
    /// Creates a detached copy safe for persistence or UI mutation.
    /// </summary>
    public KafkaClusterConfig Clone()
    {
        return new KafkaClusterConfig
        {
            ClusterId = ClusterId,
            DisplayName = DisplayName,
            BootstrapServers = BootstrapServers,
            ClientId = ClientId,
            SecurityProtocol = SecurityProtocol,
            SaslMechanism = SaslMechanism,
            SaslUsername = SaslUsername,
            SaslPassword = SaslPassword,
            SslCaLocation = SslCaLocation,
            JmxEndpoint = JmxEndpoint,
            CredentialsManagedExternally = CredentialsManagedExternally,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt
        };
    }

    private static string BuildClusterId(string displayName, string bootstrapServers)
    {
        var source = !string.IsNullOrWhiteSpace(displayName) ? displayName : bootstrapServers;
        var normalized = new string(NormalizeRequired(source)
            .Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-')
            .ToArray())
            .Trim('-');
        return string.IsNullOrWhiteSpace(normalized) ? Guid.NewGuid().ToString("N") : normalized;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string NormalizeRequired(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    /// <summary>Applies the supplied broker address, identity, TLS and SASL settings to a native client.</summary>
    public void ConfigureConnection(ClientConfig config, string defaultClientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(BootstrapServers);
        config.BootstrapServers = BootstrapServers;
        config.ClientId = ClientId ?? defaultClientId;
        if (TryParseEnum(SecurityProtocol, nameof(KafkaClusterConfig.SecurityProtocol), out SecurityProtocol securityProtocol))
        {
            config.SecurityProtocol = securityProtocol;
        }

        if (TryParseEnum(SaslMechanism, nameof(KafkaClusterConfig.SaslMechanism), out SaslMechanism saslMechanism))
        {
            config.SaslMechanism = saslMechanism;
        }

        if (!string.IsNullOrWhiteSpace(SaslUsername))
        {
            config.SaslUsername = SaslUsername;
        }

        if (!string.IsNullOrEmpty(SaslPassword))
        {
            config.SaslPassword = SaslPassword;
        }

        if (!string.IsNullOrWhiteSpace(SslCaLocation))
        {
            config.SslCaLocation = SslCaLocation;
        }
    }

    /// <summary>Applies normalized cluster connection details and bounded native socket timeouts.</summary>
    public void ConfigureClient(ClientConfig config, string defaultClientId, TimeSpan requestTimeout, TimeSpan connectionTimeout)
    {
        var normalized = Clone().Normalize();
        if (string.IsNullOrWhiteSpace(normalized.BootstrapServers))
            throw new InvalidOperationException($"Kafka cluster '{normalized.ClusterId}' does not define bootstrap servers.");
        normalized.ConfigureConnection(config, defaultClientId);
        config.SocketTimeoutMs = NormalizeTimeoutMilliseconds(requestTimeout);
        config.SocketConnectionSetupTimeoutMs = Math.Min(config.SocketTimeoutMs.Value, NormalizeTimeoutMilliseconds(connectionTimeout));
    }

    /// <summary>Clamps a finite socket timeout to the native range of one second through Int32.MaxValue milliseconds.</summary>
    public static int NormalizeTimeoutMilliseconds(TimeSpan timeout)
    {
        return (int)Math.Clamp(
            timeout.TotalMilliseconds,
            1000,
            int.MaxValue);
    }

    private static bool TryParseEnum<TEnum>(string? value, string propertyName, out TEnum result) where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = default;
            return false;
        }

        if (Enum.TryParse(value, ignoreCase: true, out result) && Enum.IsDefined(result))
        {
            return true;
        }

        throw new InvalidOperationException(
            $"Kafka cluster {propertyName} value '{value}' is invalid. Supported values are: {string.Join(", ", Enum.GetNames<TEnum>())}.");
    }
}
