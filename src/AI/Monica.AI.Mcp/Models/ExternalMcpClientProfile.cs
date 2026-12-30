using ModelContextProtocol.Client;

namespace Monica.AI.Mcp.Models;

/// <summary>
/// Serializable configuration for an external HTTP MCP client.
/// </summary>
public sealed record ExternalMcpClientProfile
{
    /// <summary>
    /// Stable client name shown to management UIs and used as the capability key.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Short description of the remote MCP server or connection purpose.
    /// </summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// Absolute HTTP or HTTPS endpoint for the remote MCP server.
    /// </summary>
    public string Endpoint { get; init; } = string.Empty;

    /// <summary>
    /// HTTP transport mode used by the MCP SDK. Auto-detect tries Streamable HTTP first and falls back to SSE.
    /// </summary>
    public HttpTransportMode TransportMode { get; init; } = HttpTransportMode.AutoDetect;

    /// <summary>
    /// Timeout in seconds for establishing the MCP HTTP connection. Defaults to 30; must be at least one.
    /// </summary>
    public int ConnectionTimeoutSeconds { get; init; } = 30;

    /// <summary>
    /// Write-only on management forms. Empty input retains saved headers unless explicitly cleared.
    /// </summary>
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True for a saved connection with protected headers. Values are never returned to management callers.
    /// </summary>
    public bool HasStoredHeaders { get; internal init; }

    /// <summary>Explicitly discards the existing header set on save.</summary>
    public bool ClearStoredHeaders { get; init; }

    internal bool CannotReadHeaders { get; init; }

    internal ExternalMcpClientProfile ForDisplay() => this with
    {
        Headers = new(StringComparer.OrdinalIgnoreCase),
        HasStoredHeaders = !ClearStoredHeaders && (HasStoredHeaders || Headers.Count > 0),
        ClearStoredHeaders = false, CannotReadHeaders = false
    };

    /// <summary>
    /// Gets whether listed client tools should be exposed to Monica agents.
    /// </summary>
    public bool IsAgentToolEnabled { get; init; } = true;

    /// <summary>
    /// Gets whether this profile can be edited from the runtime management UI.
    /// </summary>
    public bool IsUserManaged => Origin == ExternalMcpClientProfileOrigin.User;

    /// <summary>
    /// Origin of this profile. Code-defined profiles are read-only at runtime.
    /// </summary>
    public ExternalMcpClientProfileOrigin Origin { get; init; } = ExternalMcpClientProfileOrigin.User;

    /// <summary>
    /// Returns a normalized copy of a valid profile with the specified origin. Invalid values are not repaired.
    /// </summary>
    public ExternalMcpClientProfile Normalize(ExternalMcpClientProfileOrigin origin)
    {
        return this with
        {
            Name = Name.Trim(),
            Description = Description.Trim(),
            Endpoint = Endpoint.Trim(),
            Headers = Headers.ToDictionary(
                static header => header.Key.Trim(),
                static header => header.Value.Trim(),
                StringComparer.OrdinalIgnoreCase),
            Origin = origin
        };
    }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> when the profile cannot be used to create an MCP HTTP client.
    /// Call before normalizing externally supplied values.
    /// </summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(Description);
        ArgumentException.ThrowIfNullOrWhiteSpace(Endpoint);

        if (!Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.UserInfo.Length != 0)
        {
            throw new ArgumentException("External MCP endpoint must be an absolute HTTP or HTTPS URL.", nameof(Endpoint));
        }

        if (!Enum.IsDefined(TransportMode))
        {
            throw new ArgumentException("External MCP transport mode must be defined.", nameof(TransportMode));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(ConnectionTimeoutSeconds, 1);
        if (!Enum.IsDefined(Origin))
        {
            throw new ArgumentException("External MCP profile origin must be defined.", nameof(Origin));
        }

        ArgumentNullException.ThrowIfNull(Headers);
        if (CannotReadHeaders || (ClearStoredHeaders && Headers.Count != 0))
            throw new ArgumentException("Replace or clear the protected headers.", nameof(Headers));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in Headers)
        {
            if (string.IsNullOrWhiteSpace(header.Key))
            {
                throw new ArgumentException("External MCP header names cannot be empty.", nameof(Headers));
            }

            if (!names.Add(header.Key.Trim()))
            {
                throw new ArgumentException("External MCP header names must be unique.", nameof(Headers));
            }

            if (header.Value is null)
            {
                throw new ArgumentException("External MCP header values cannot be null.", nameof(Headers));
            }
        }
    }

    internal ExternalMcpClientProfile NormalizeForPersistence()
    {
        if (Origin != ExternalMcpClientProfileOrigin.User)
        {
            throw new ArgumentException("Only user-managed external MCP profiles can be persisted.", nameof(Origin));
        }

        Validate();
        return Normalize(ExternalMcpClientProfileOrigin.User);
    }
}
