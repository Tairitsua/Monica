using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.AI.Services.Support;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.Internal;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Modules;

namespace Monica.AI.Skills.Services;

/// <summary>Chat admission for one published function. Authorization still runs at execution time.</summary>
public enum ChatToolDecision
{
    /// <summary>The host permits immediate invocation, subject to read-only mode.</summary>
    Allow,
    /// <summary>Always require a fresh decision, even in Full Access.</summary>
    Confirm,
    /// <summary>Exclude this function from chat.</summary>
    Deny,
    /// <summary>Ask unless the user granted this tool or explicitly selected Full Access.</summary>
    ConfirmUnlessGranted
}

internal sealed class AssistantTools(Publication publication, IServiceScopeFactory scopes,
    IOptions<ModuleSkillSystemOption> options)
{
    private readonly IReadOnlyList<PublishedTool> _tools = ClassifyFileReader(publication);

    // IncludeSkills also selects the built-in reader. Preserve its verified read classification
    // when the typed publication replaces the script route, without trusting a model-supplied name.
    private static IReadOnlyList<PublishedTool> ClassifyFileReader(Publication publication)
    {
        var reader = publication.Skills.FirstOrDefault(entry => entry.Skill is ReadOnlyFileAccessSkill);
        if (reader is null) return publication.Tools;
        return publication.Tools.Select(tool => tool.SkillName == reader.Skill.Definition.Name
            ? tool with { Entry = tool.Entry with { ReadOnly = true } } : tool).ToArray();
    }

    internal async Task<IReadOnlyList<AITool>> GetAgentToolsAsync(AgentCapabilityState state,
        ChatTurnAccess access, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!state.SkillsEnabled) return [];
        await using var scope = scopes.CreateAsyncScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>();
        var availability = new Dictionary<string, PermissionAvailability>(StringComparer.OrdinalIgnoreCase);
        List<AITool> tools = [];
        foreach (var tool in _tools)
        {
            if (!ScopedTool.Enabled(state, null, tool.SkillName)) continue;
            if (tool.Entry.Permission is { } permission)
            {
                if (!availability.TryGetValue(permission, out var decision))
                    availability[permission] = decision = await authorizer.EvaluateAvailabilityAsync(permission, ct: ct);
                if (decision == PermissionAvailability.Denied) continue;
            }
            if (access.Admit(tool, options.Value.ChatToolPolicy(tool.Entry)) is { } function)
                tools.Add(function);
        }
        return tools;
    }
}
