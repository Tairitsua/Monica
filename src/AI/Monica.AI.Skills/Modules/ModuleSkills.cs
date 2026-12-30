using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.Skills;
using Monica.Core.Skills.Annotations;
using Monica.Core.TypeDiscovery.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Services;
using Monica.AI.Skills.Internal;
using Monica.AI.Skills.Internal.ModuleCatalog;

namespace Monica.Modules;

/// <summary>Enables runtime skills independently of chat providers or a transport.</summary>
public static class ModuleSkillsBuilderExtensions
{
    /// <summary>Discovers class skills and registered tool sources without publishing them.</summary>
    public static ModuleRegistration<ModuleSkills, ModuleSkillsOption> AddSkills(this IMonicaBuilder builder) =>
        builder.AddModule<ModuleSkills, ModuleSkillsOption>();
}

/// <summary>Composition node for the shared runtime catalog.</summary>
public sealed class ModuleSkills : MonicaModule<ModuleSkillsOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleXmlDocumentation>();
        module.Require<ModuleAuthorization>();
    }

    /// <inheritdoc />
    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleSkillsOption> discovery)
    {
        discovery.Match(TypeQuery.ConcreteClass.AssignableTo<Skill>(), (context, matches) =>
        {
            foreach (var match in matches)
            {
                var type = match.Type;
                context.Registrations.TryAdd(ServiceDescriptor.Singleton(type, type));
                context.Registrations.Add(ServiceDescriptor.Singleton(typeof(Skill),
                    sp => (Skill)sp.GetRequiredService(type)));
            }
        });
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleSkillsOption> context)
    {
        var services = context.Services;
        services.AddHttpClient();
        services.TryAddSingleton<ILoadedModuleCatalog, ModuleRegistryLoadedModuleCatalog>();
        services.TryAddSingleton<IAgentCapabilityStateSource, AgentCapabilityStateSource>();
        services.TryAddScoped<IAgentCapabilityService, AgentCapabilityService>();
        services.TryAddSingleton<ToolCatalog>();
        // Infrastructure facades may be registered by factory outside business type discovery.
        context.Composition.OnServicesFinalized(registrations =>
        {
            var types = registrations.Where(d => !d.IsKeyedService)
                .Select(d => d.ServiceType).Distinct()
                .Where(t => t.IsClass && t.IsDefined(typeof(SkillSourceAttribute), false)).ToArray();
            registrations.AddSingleton(new RegisteredToolSources(types));
        });
    }
}

/// <summary>Shared catalog options. Publication belongs to each consumer.</summary>
public sealed class ModuleSkillsOption : ModuleOptions<ModuleSkills>;
