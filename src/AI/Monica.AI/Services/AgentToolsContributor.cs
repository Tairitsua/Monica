using Microsoft.Extensions.AI;
using Monica.AI.Services.Support;
using Monica.AI.Abstractions;
using Monica.AI.Skills;

namespace Monica.AI.Services;

internal sealed class AgentToolsContributor(IEnumerable<IAgentToolSource> sources) : IAIChatAgentContributor
{
    public async ValueTask ContributeAsync(
        AIChatAgentContributionContext context,
        CancellationToken cancellationToken = default)
    {
        List<AITool> tools = [];
        foreach (var source in sources)
            tools.AddRange(await source.GetAgentToolsAsync(context.CapabilityState, cancellationToken));
        if (context.Menu is { } menu && menu.Initialize(tools, context.RuntimeContext.GetOrDefault(ChatToolHints.Domain)))
        {
            context.AddTools([AIFunctionFactory.Create(menu.SearchTools, "search_tools")]);
            context.AppendInstructions("For other capabilities use search_tools. Call the returned native functions with their typed parameters.");
        }
        context.AddTools(tools);
    }
}
