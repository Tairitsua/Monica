using Microsoft.Extensions.AI;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Skills;

internal interface IAgentToolSource
{
    Task<IReadOnlyList<AITool>> GetAgentToolsAsync(AgentCapabilityState state, CancellationToken ct);
}
