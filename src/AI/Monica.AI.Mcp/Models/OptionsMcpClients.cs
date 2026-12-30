using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Client;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.Modularity.Annotations;

namespace Monica.AI.Mcp.Models;

/// <summary>Editable external MCP clients. Code profiles and local servers stay host-owned.</summary>
[ExcludeFromBusinessTypeDiscovery]
[Configuration("AI:McpClients", DefinitionKey = "Monica.AI.McpClients",
    DisplayName = "External MCP clients", ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
public sealed class OptionsMcpClients
{
    /// <summary>Runtime-managed clients keyed by their case-insensitive name.</summary>
    public List<McpClientSettings> Profiles { get; set; } = [];
}

/// <summary>Persisted HTTP connection metadata. Only the server can resolve the protected headers.</summary>
public sealed record McpClientSettings : IValidatableObject
{
    /// <summary>Stable client identity.</summary>
    [Required, OptionSetting(IsListItemKey = true)]
    public required string Name { get; init; }

    /// <summary>Connection purpose shown in the catalog.</summary>
    [Required]
    public required string Description { get; init; }

    /// <summary>HTTP or HTTPS endpoint without embedded credentials.</summary>
    [Required]
    public required string Endpoint { get; init; }

    /// <summary>Transport negotiation defaults to automatic detection.</summary>
    public HttpTransportMode TransportMode { get; init; } = HttpTransportMode.AutoDetect;

    /// <summary>HTTP connect timeout in seconds. Defaults to 30.</summary>
    [Range(1, int.MaxValue)]
    public int ConnectionTimeoutSeconds { get; init; } = 30;

    /// <summary>Whether this connection contributes agent tools. Enabled by default.</summary>
    public bool IsAgentToolEnabled { get; init; } = true;

    /// <summary>Null when no custom HTTP headers are needed.</summary>
    public McpRequestHeaders? RequestHeaders { get; init; }

    internal ExternalMcpClientProfile ToProfile() => new()
    {
        Name = Name, Description = Description, Endpoint = Endpoint, TransportMode = TransportMode,
        ConnectionTimeoutSeconds = ConnectionTimeoutSeconds, IsAgentToolEnabled = IsAgentToolEnabled,
        HasStoredHeaders = RequestHeaders is not null
    };

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        try { ToProfile().Validate(); }
        catch (ArgumentException) { return [new ValidationResult("Invalid external MCP connection.")]; }
        return Name != Name.Trim() ? [new ValidationResult("MCP client names must be trimmed.")] : [];
    }
}

/// <summary>Protects the complete header set, including names. The container preserves presence on redacted reads.</summary>
public sealed record McpRequestHeaders
{
    /// <summary>Data Protection ciphertext bound to the client identity and exact endpoint.</summary>
    [Required, OptionSetting(IsSensitive = true)]
    public required string ProtectedValue { get; init; }
}
