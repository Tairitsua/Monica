using ModelContextProtocol.Client;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Internal;

internal sealed record ExternalMcpClientEntry(
    ExternalMcpClientProfile Profile,
    IReadOnlyList<McpClientTool> Tools,
    string? DiscoveryError)
{
    internal McpCapabilityEntry ToInfo(AgentCapabilityState state)
    {
        var catalogEnabled = state.McpEnabled;
        var entryEnabled = state.IsEntryEnabled(AgentCapabilityKind.Mcp, Profile.Name);
        var disabledReason = McpCapabilityEntry.ResolveDisabledReason(
            Profile.IsAgentToolEnabled,
            catalogEnabled,
            entryEnabled,
            DiscoveryError);

        return new McpCapabilityEntry(
            Profile.Name, Profile.Description, McpCatalogSourceKind.ExternalClient,
            Profile.IsAgentToolEnabled, catalogEnabled, entryEnabled, disabledReason,
            Tools.Select(tool => new AgentCapabilityToolInfo(
                tool.Name, tool.Description, disabledReason is null, tool.JsonSchema)).ToArray(),
            externalProfile: Profile, discoveryError: DiscoveryError);
    }
}
