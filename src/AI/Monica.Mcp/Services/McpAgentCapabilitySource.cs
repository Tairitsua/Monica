using Monica.Skills.AgentCapabilities.Abstractions;
using Monica.Skills.AgentCapabilities.Models;
using Monica.Mcp.Internal;

namespace Monica.Mcp.Services;

internal sealed class McpAgentCapabilitySource(MonicaMcpCatalog catalog) : IAgentCapabilitySource
{
    public AgentCapabilityKind Kind => AgentCapabilityKind.Mcp;

    public async Task<AgentCapabilitySourceSnapshot> GetSnapshotAsync(
        AgentCapabilityState state,
        CancellationToken ct = default)
    {
        var entries = await catalog.GetEntriesAsync(state, ct);
        return new AgentCapabilitySourceSnapshot(
            entries.Select(McpCapabilityProjection.ToCapabilityInfo).ToList());
    }

    public Task InvalidateAsync(CancellationToken ct = default)
    {
        return catalog.InvalidateExternalEntriesAsync(ct);
    }
}
