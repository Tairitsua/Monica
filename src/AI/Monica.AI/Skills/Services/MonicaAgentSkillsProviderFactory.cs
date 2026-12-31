using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.Internal;

namespace Monica.AI.Skills.Services;

/// <summary>
/// Creates Microsoft agent skills providers from Monica's discovered skill catalog.
/// </summary>
internal sealed class MonicaAgentSkillsProviderFactory(
    MonicaSkillCatalog skillCatalog,
    ILoggerFactory loggerFactory,
    Publication? publication = null)
{
    private readonly HashSet<string> _native = (publication?.Skills ?? [])
        .Select(entry => entry.Skill.Definition.Name).ToHashSet(StringComparer.Ordinal);

    // For a natively selected class, the typed publication is the only callable route. An
    // excluded tool or a denied permission must not reappear under run_skill_script.
    internal AgentSkill ForChat(AgentSkill skill, bool readOnly) =>
        _native.Contains(skill.Frontmatter.Name) || readOnly && !IsFileReader(skill)
            ? new ReferenceSkill(skill) : skill;

    private static bool IsFileReader(AgentSkill skill) =>
        skill is MonicaAgentSkillAdapter { Skill: ReadOnlyFileAccessSkill };

    internal bool CanAutoApproveScript(FunctionCallContent call)
    {
        if (call.Arguments?.TryGetValue("skillName", out var value) != true) return false;
        var name = value?.ToString();
        return skillCatalog.GetAvailableSkills().Any(skill =>
            IsFileReader(skill) && skill.Frontmatter.Name == name && !_native.Contains(skill.Frontmatter.Name));
    }

    /// <summary>
    /// Creates a provider for the currently enabled skills.
    /// </summary>
    internal AgentSkillsProvider CreateProvider(AgentCapabilityState state, bool readOnly = false)
    {
        ArgumentNullException.ThrowIfNull(state);

        var skills = skillCatalog.GetAvailableSkills().Select(skill => ForChat(skill, readOnly)).ToArray();

        return new AgentSkillsProviderBuilder()
            .UseSkills(skills)
            .UseFilter((skill, _) => skillCatalog.IsEnabled(state, skill.Frontmatter.Name))
            .UseOptions(options =>
            {
                options.DisableLoadSkillApproval = true;
                options.DisableReadSkillResourceApproval = true;
                // In this view only the framework's bounded local read operations retain scripts.
                options.DisableRunSkillScriptApproval = readOnly;
            })
            .UseLoggerFactory(loggerFactory)
            .Build();
    }

    // The SDK resolves scripts through GetScriptAsync. Leave its null implementation in place
    // for file skills and unclassified class methods, regardless of the requested script name.
    private sealed class ReferenceSkill(AgentSkill source) : AgentSkill
    {
        public override AgentSkillFrontmatter Frontmatter => source.Frontmatter;
        public override ValueTask<string> GetContentAsync(CancellationToken cancellationToken = default) =>
            source.GetContentAsync(cancellationToken);
        public override ValueTask<AgentSkillResource?> GetResourceAsync(string name, CancellationToken cancellationToken = default) =>
            source.GetResourceAsync(name, cancellationToken);
    }
}
