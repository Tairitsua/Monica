using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Mcp.Models;

/// <summary>Transport metadata for a local endpoint or external MCP connection.</summary>
public sealed record McpCapabilityEntry : AgentCapabilityEntryInfo
{
    /// <summary>Creates the management view from a credential-free catalog entry.</summary>
    public McpCapabilityEntry(McpCatalogEntryInfo entry, IReadOnlyList<AgentCapabilityToolInfo> tools)
        : base(AgentCapabilityKind.Mcp, entry.Name, entry.Name, entry.Description, null,
            entry.SourceKind.ToString(), [], entry.IsBuiltInAgentToolEnabled, entry.IsCatalogEnabled,
            entry.IsEntryEnabled, entry.DisabledReason, tools, [], isUserManaged: entry.IsUserManaged,
            discoveryError: entry.DiscoveryError)
    {
        Origin = entry.SourceKind;
        TransportKind = entry.TransportKind;
        EndpointPath = entry.EndpointPath;
        DisplayUrl = entry.DisplayUrl;
        ExternalProfile = entry.ExternalProfile;
        HostExposureActive = entry.HostExposureActive;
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

    internal override AgentCapabilityEntryInfo WithoutSensitiveDetails() =>
        (McpCapabilityEntry)base.WithoutSensitiveDetails() with
        {
            EndpointPath = null,
            DisplayUrl = null,
            ExternalProfile = null
        };
}
