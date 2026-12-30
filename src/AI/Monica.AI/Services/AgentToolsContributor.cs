using Monica.AI.Abstractions;
using Monica.AI.Skills;

namespace Monica.AI.Services;

internal sealed class AgentToolsContributor(IEnumerable<IAgentToolSource> sources) : IAIChatAgentContributor
{
    public async ValueTask ContributeAsync(
        AIChatAgentContributionContext context,
        CancellationToken cancellationToken = default)
    {
        foreach (var source in sources)
            context.AddTools(await source.GetAgentToolsAsync(context.CapabilityState, cancellationToken));
    }
}
