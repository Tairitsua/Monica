using Microsoft.Extensions.AI;
using Monica.AI.Services.Support;
using Monica.AI.Abstractions;
using Monica.AI.Skills;
using Monica.AI.Chat.Models;
using Monica.AI.Skills.Services;

namespace Monica.AI.Services;

internal sealed class AgentToolsContributor(IEnumerable<IAgentToolSource> sources, AssistantTools? native = null) : IAIChatAgentContributor
{
    public async ValueTask ContributeAsync(
        AIChatAgentContributionContext context,
        CancellationToken cancellationToken = default)
    {
        List<AITool> tools = [];
        if (native is not null)
            tools.AddRange(await native.GetAgentToolsAsync(context.CapabilityState, context.Access, cancellationToken));
        if (context.AccessMode == ChatAccessMode.ReadOnly)
        {
            // Server-provided MCP hints are not host verification. Do not even discover those functions.
            context.AppendInstructions("Read-only mode. Only use available reads and evidence links. Do not attempt writes or scripts.");
        }
        else
        {
            // MCP tools have no host-verified native classification. Only the chat consumer
            // requires a fresh decision. Other clients and the MCP endpoints keep their own policy.
            foreach (var source in sources)
            {
                var functions = await source.GetAgentToolsAsync(context.CapabilityState, cancellationToken);
                foreach (var function in functions.OfType<AIFunction>())
                    tools.Add(context.Access.RequireApproval(function));
            }
        }
        if (context.Menu is { } menu && menu.Initialize(tools, context.RuntimeContext.GetOrDefault(ChatToolHints.Domain)))
        {
            context.AddReadOnlyTools([AIFunctionFactory.Create(menu.SearchTools, "search_tools")]);
            context.AppendInstructions("For other capabilities use search_tools. Call the returned native functions with their typed parameters.");
        }
        if (context.AccessMode == ChatAccessMode.ReadOnly) context.AddReadOnlyTools(tools);
        else context.AddTools(tools);
    }
}
