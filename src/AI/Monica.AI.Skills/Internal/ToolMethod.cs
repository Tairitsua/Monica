using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Core.Skills.Annotations;
using Monica.Core.XmlDocumentation.Abstractions;

namespace Monica.AI.Skills.Internal;

internal sealed record ToolMethod(MethodInfo Method, string Name, string? Permission, Lazy<AIFunction> Factory)
{
    internal AIFunction Function => Factory.Value;

    internal static IReadOnlyList<ToolMethod> Discover(
        Type type, object? target, JsonSerializerOptions? serializer, IXmlDocumentationService docs)
    {
        const BindingFlags FLAGS = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        List<ToolMethod> tools = [];
        foreach (var method in type.GetMethods(FLAGS))
        {
            if (method.GetCustomAttribute<SkillToolAttribute>() is not { Disabled: false } attribute) continue;
            var name = string.IsNullOrWhiteSpace(attribute.Name)
                ? SkillToolNameHelper.DeriveName(method.Name) : attribute.Name.Trim();
            if (tools.Any(tool => tool.Name == name))
                throw new InvalidOperationException($"Duplicate tool name '{name}' on '{type.FullName}'.");
            tools.Add(new(method, name, attribute.Permission, new Lazy<AIFunction>(() =>
            {
                var options = Options(method, name, serializer, docs);
                return target is null && !method.IsStatic
                    ? AIFunctionFactory.Create(method, args => args.Services!.GetRequiredService(type), options)
                    : AIFunctionFactory.Create(method, method.IsStatic ? null : target, options);
            })));
        }
        return tools;
    }

    internal static AIFunctionFactoryOptions Options(MethodInfo method, string name,
        JsonSerializerOptions? serializer, IXmlDocumentationService docs) => new()
    {
        Name = name,
        Description = SkillDescriptionResolver.ResolveMethod(method, docs),
        SerializerOptions = serializer is { TypeInfoResolver: null }
            ? new JsonSerializerOptions(serializer) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() }
            : serializer ?? JsonSerializerOptions.Web,
        MarshalResult = (result, type, _) =>
        {
            if (result is IResultEnvelope envelope && envelope.IsFailure())
                throw new InvalidOperationException(envelope.Message ?? envelope.Status.ToString());
            return ValueTask.FromResult<object?>(result is null ? null : JsonSerializer.SerializeToElement(result, type ?? result.GetType(), serializer ?? JsonSerializerOptions.Web));
        },
        JsonSchemaCreateOptions = new AIJsonSchemaCreateOptions
        {
            ParameterDescriptionProvider = p => SkillDescriptionResolver.ResolveParameter(p, docs)
        }
    };
}
