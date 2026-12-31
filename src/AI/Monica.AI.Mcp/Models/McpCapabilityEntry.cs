using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Mcp.Models;

/// <summary>Transport metadata for a local endpoint or external MCP connection.</summary>
public sealed record McpCapabilityEntry : AgentCapabilityEntryInfo
{
    /// <summary>
    /// Describes one server or client and its tools at the observed catalog and entry switches.
    /// Connection headers are removed before exposing the profile to management callers.
    /// </summary>
    public McpCapabilityEntry(
        string name,
        string description,
        McpCatalogSourceKind origin,
        bool isBuiltInEnabled,
        bool isCatalogEnabled,
        bool isEntryEnabled,
        string? disabledReason,
        IReadOnlyList<AgentCapabilityToolInfo> tools,
        McpServerTransportKind? transportKind = null,
        string? endpointPath = null,
        string? displayUrl = null,
        bool? hostExposureActive = null,
        ExternalMcpClientProfile? externalProfile = null,
        string? discoveryError = null)
        : base(AgentCapabilityKind.Mcp, name, name, description, null, origin.ToString(), [],
            isBuiltInEnabled, isCatalogEnabled, isEntryEnabled, disabledReason, tools, [],
            isUserManaged: externalProfile?.IsUserManaged == true, discoveryError: discoveryError)
    {
        Origin = origin;
        TransportKind = transportKind;
        EndpointPath = endpointPath;
        DisplayUrl = externalProfile?.Endpoint ?? displayUrl;
        ExternalProfile = externalProfile?.ForDisplay();
        HostExposureActive = hostExposureActive;
    }

    /// <summary>Registration source for this endpoint.</summary>
    public McpCatalogSourceKind Origin { get; }
    /// <summary>Local transport, or null for clients.</summary>
    public McpServerTransportKind? TransportKind { get; }
    /// <summary>Local route visible to managers.</summary>
    public string? EndpointPath { get; private init; }
    /// <summary>External address visible to managers.</summary>
    public string? DisplayUrl { get; private init; }
    /// <summary>Managed profile without header values.</summary>
    public ExternalMcpClientProfile? ExternalProfile { get; private init; }
    /// <summary>Whether this host serves the endpoint. Null for clients or before startup.</summary>
    public bool? HostExposureActive { get; }

    internal static string? ResolveDisabledReason(
        bool builtInEnabled,
        bool catalogEnabled,
        bool entryEnabled,
        string? discoveryError = null)
    {
        if (!string.IsNullOrWhiteSpace(discoveryError)) return discoveryError;
        if (!builtInEnabled) return McpCapabilityMessageCode.DisabledReason.NotAgentTool;
        if (!catalogEnabled) return McpCapabilityMessageCode.DisabledReason.CatalogDisabled;
        return entryEnabled ? null : McpCapabilityMessageCode.DisabledReason.EntryDisabled;
    }

    internal override AgentCapabilityEntryInfo WithoutSensitiveDetails() =>
        (McpCapabilityEntry)base.WithoutSensitiveDetails() with
        {
            EndpointPath = null,
            DisplayUrl = null,
            ExternalProfile = null
        };
}
