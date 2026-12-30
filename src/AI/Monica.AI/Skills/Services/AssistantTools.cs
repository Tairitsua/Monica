using Microsoft.Extensions.AI;
using Monica.AI.Skills;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.Internal;

namespace Monica.AI.Skills.Services;

internal sealed class AssistantTools(Publication publication) : IAgentToolSource
{
    public Task<IReadOnlyList<AITool>> GetAgentToolsAsync(AgentCapabilityState state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<AITool>>(state.SkillsEnabled
            ? publication.Tools.Where(t => ScopedTool.Enabled(state, null, t.SkillName))
                .Select(t => (AITool)t.Function).ToArray()
            : []);
    }
}
