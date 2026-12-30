using Microsoft.Extensions.AI;
using Monica.Skills.AgentCapabilities.Models;

namespace Monica.Skills;

internal interface IAgentToolSource
{
    Task<IReadOnlyList<AITool>> GetAgentToolsAsync(AgentCapabilityState state, CancellationToken ct);
}
