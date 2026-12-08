using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;
using Monica.AI.Skills.Internal;
using Monica.Core.Skills;
using Monica.Core.Skills.Annotations;
using Monica.Core.XmlDocumentation.Abstractions;
using MonicaMcpServer = Monica.AI.Mcp.Abstractions.McpServer;

namespace Monica.AI.Mcp.Internal;

internal static class McpServerToolDiscovery
{
    private const BindingFlags DISCOVERY_FLAGS =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    internal static ImmutableArray<McpServerToolDescriptor> Discover(
        MonicaMcpServer server,
        IServiceProvider serviceProvider,
        IXmlDocumentationService? xmlDocs)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        return DiscoverCore(
            server,
            server.GetType(),
            server.Definition.Name,
            server.IsLocalToolEnabled,
            server.SerializerOptions,
            serviceProvider,
            xmlDocs);
    }

    internal static ImmutableArray<McpServerToolDescriptor> DiscoverSkill(
        Skill skill,
        IServiceProvider serviceProvider,
        IXmlDocumentationService? xmlDocs)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        var definition = skill.McpServerDefinition
                         ?? throw new InvalidOperationException(
                             $"Skill '{skill.Definition.Name}' does not define MCP server exposure metadata.");

        return DiscoverCore(
            skill,
            skill.GetType(),
            definition.Name,
            definition.IsLocalToolEnabled,
            skill.SerializerOptions,
            serviceProvider,
            xmlDocs);
    }

    private static ImmutableArray<McpServerToolDescriptor> DiscoverCore(
        object targetOwner,
        Type discoveryType,
        string serverName,
        bool isLocalToolEnabled,
        JsonSerializerOptions? serializerOptions,
        IServiceProvider serviceProvider,
        IXmlDocumentationService? xmlDocs)
    {
        var effectiveSerializerOptions = CreateEffectiveSerializerOptions(serializerOptions);
        var toolMethods = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
        var descriptors = new List<McpServerToolDescriptor>();

        foreach (var method in discoveryType.GetMethods(DISCOVERY_FLAGS))
        {
            var toolAttribute = method.GetCustomAttribute<SkillToolAttribute>();
            if (toolAttribute is null || toolAttribute.Disabled)
            {
                continue;
            }

            var name = string.IsNullOrWhiteSpace(toolAttribute.Name)
                ? SkillToolNameHelper.DeriveName(method.Name)
                : toolAttribute.Name.Trim();

            if (toolMethods.TryGetValue(name, out var existingMethod))
            {
                throw new InvalidOperationException(
                    $"MCP server '{serverName}' exposes duplicate tool name '{name}' from methods " +
                    $"'{existingMethod.Name}' and '{method.Name}'. Set an explicit [SkillTool(Name = ...)] value.");
            }

            toolMethods.Add(name, method);
            var description = SkillDescriptionResolver.ResolveMethod(method, xmlDocs);
            var target = method.IsStatic ? null : targetOwner;
            var schemaCreateOptions = new AIJsonSchemaCreateOptions
            {
                ParameterDescriptionProvider = parameter =>
                    SkillDescriptionResolver.ResolveParameter(parameter, xmlDocs)
            };
            var sdkTool = McpServerTool.Create(method, target, new McpServerToolCreateOptions
            {
                Services = serviceProvider,
                Name = name,
                Description = description,
                SerializerOptions = effectiveSerializerOptions,
                SchemaCreateOptions = schemaCreateOptions
            });

            descriptors.Add(new McpServerToolDescriptor(
                name,
                description,
                sdkTool,
                isLocalToolEnabled
                    ? AIFunctionFactory.Create(method, target, new AIFunctionFactoryOptions
                    {
                        Name = name,
                        Description = description,
                        SerializerOptions = effectiveSerializerOptions,
                        JsonSchemaCreateOptions = schemaCreateOptions
                    })
                    : null));
        }

        return descriptors.ToImmutableArray();
    }

    private static JsonSerializerOptions CreateEffectiveSerializerOptions(JsonSerializerOptions? serializerOptions)
    {
        var effectiveOptions = serializerOptions ?? JsonSerializerOptions.Web;
        if (effectiveOptions.TypeInfoResolver is not null)
        {
            return effectiveOptions;
        }

        return new JsonSerializerOptions(effectiveOptions)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
    }

}
