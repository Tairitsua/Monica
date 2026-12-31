using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Mcp.Services;

internal sealed class McpAgentCapabilitySource(MonicaMcpCatalog catalog) : IAgentCapabilitySource
{
    public AgentCapabilityKind Kind => AgentCapabilityKind.Mcp;

    public async Task<AgentCapabilitySourceSnapshot> GetSnapshotAsync(
        AgentCapabilityState state,
        CancellationToken ct = default) =>
        new(await catalog.GetEntriesAsync(state, ct));

    public Task InvalidateAsync(CancellationToken ct = default)
    {
        return catalog.InvalidateExternalEntriesAsync(ct);
    }
}
