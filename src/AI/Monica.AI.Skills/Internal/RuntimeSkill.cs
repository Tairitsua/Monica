using Microsoft.Extensions.AI;
using Monica.Core.Skills;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Skills.Internal;

internal sealed class RuntimeSkill(Skill skill, IReadOnlySet<Type> modules, IXmlDocumentationService docs,
    ToolCatalog catalog)
{
    internal Skill Skill { get; } = skill;
    internal string? DisabledReason { get; } = Disabled(skill, modules);
    internal IReadOnlyList<ToolMethod> Tools => _tools.Value;
    internal IReadOnlyList<AIFunction> Resources => _resources.Value;

    private readonly Lazy<IReadOnlyList<ToolMethod>> _tools = new(() =>
        ToolMethod.Discover(skill.GetType(), skill, skill.SerializerOptions, docs));

    internal AIFunction Script(ToolMethod tool) => catalog.Bind(tool.Function, "skill",
        $"{Skill.Definition.Name}.{tool.Name}", tool.Name, Skill.Definition.Name);
    private readonly Lazy<IReadOnlyList<AIFunction>> _resources = new(() =>
        SkillResourceDiscovery.Discover(skill, docs));

    internal AIFunction Resource(AIFunction resource, string? server = null) =>
        catalog.Bind(resource, server ?? "resource", $"{Skill.Definition.Name}.{resource.Name}",
            resource.Name, Skill.Definition.Name, server);

    private static string? Disabled(Skill skill, IReadOnlySet<Type> modules)
    {
        if (!skill.IsEnabled) return string.IsNullOrWhiteSpace(skill.DisabledReason)
            ? SkillCapabilityMessageCode.DisabledReason.ImplementationDisabled : skill.DisabledReason;
        var missing = skill.RequiredModules.Where(t => !modules.Contains(t)).ToArray();
        return missing.Length == 0 ? null : SkillCapabilityMessageCode.DisabledReason.RequiredModulesMissing(missing);
    }
}
