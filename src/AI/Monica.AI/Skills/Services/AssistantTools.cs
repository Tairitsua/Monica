using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.Internal;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Modules;

namespace Monica.AI.Skills.Services;

/// <summary>Chat admission for one published function. Authorization still runs at execution time.</summary>
public enum ChatToolDecision { Allow, Confirm, Deny }

internal sealed class AssistantTools(Publication publication, IServiceScopeFactory scopes,
    IOptions<ModuleSkillSystemOption> options) : IAgentToolSource
{
    public async Task<IReadOnlyList<AITool>> GetAgentToolsAsync(AgentCapabilityState state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!state.SkillsEnabled) return [];
        await using var scope = scopes.CreateAsyncScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>();
        var availability = new Dictionary<string, PermissionAvailability>(StringComparer.OrdinalIgnoreCase);
        List<AITool> tools = [];
        foreach (var tool in publication.Tools)
        {
            if (!ScopedTool.Enabled(state, null, tool.SkillName)) continue;
            if (tool.Entry.Permission is { } permission)
            {
                if (!availability.TryGetValue(permission, out var decision))
                    availability[permission] = decision = await authorizer.EvaluateAvailabilityAsync(permission, ct: ct);
                if (decision == PermissionAvailability.Denied) continue;
            }
            switch (options.Value.ChatToolPolicy(tool.Entry))
            {
                case ChatToolDecision.Allow: tools.Add(tool.Function); break;
                case ChatToolDecision.Confirm: tools.Add(new ApprovalRequiredAIFunction(tool.Function)); break;
            }
        }
        return tools;
    }
}
