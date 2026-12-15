using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>
/// Shares field descriptions within one registration. Each generated schema owns its mutable JSON nodes.
/// </summary>
internal sealed partial class SwaggerEnumDescriptionBuilder(
    ESwaggerEnumDescriptionSource source, Func<FieldInfo, string?>? findSummaryXml, bool includeDescriptions)
{
    private readonly ConcurrentDictionary<Type, Metadata> _metadata = new();

    internal (JsonArray Names, JsonArray? Descriptions, string Text) Build(Type enumType)
    {
        var metadata = _metadata.GetOrAdd(enumType, static (type, builder) => builder.Read(type), this);
        return (ToJson(metadata.Names), metadata.Descriptions is null ? null : ToJson(metadata.Descriptions), metadata.Text);
    }

    private static JsonArray ToJson(string[] values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    private Metadata Read(Type enumType)
    {
        var names = Enum.GetNames(enumType);
        var descriptions = includeDescriptions ? new string[names.Length] : null;
        var parts = new string[names.Length];
        for (var index = 0; index < names.Length; index++)
        {
            var name = names[index];
            var field = enumType.GetField(name)!;
            var value = field.GetRawConstantValue();
            var description = GetDescription(field) ?? name;
            if (descriptions is not null) descriptions[index] = description;
            parts[index] = description == name ? $"{value} = {name}" : $"{value} = {name} ({description})";
        }

        return new Metadata(names, descriptions, string.Join("\n\n", parts));
    }

    private string? GetDescription(FieldInfo field)
    {
        if (source is ESwaggerEnumDescriptionSource.DescriptionAttribute or ESwaggerEnumDescriptionSource.Both)
        {
            var description = field.GetCustomAttribute<DescriptionAttribute>()?.Description;
            if (description is not null) return description;
        }

        if (source is not (ESwaggerEnumDescriptionSource.XmlComments or ESwaggerEnumDescriptionSource.Both))
            return null;

        var summary = findSummaryXml?.Invoke(field);
        return string.IsNullOrWhiteSpace(summary) ? null : XmlTagRegex().Replace(summary, string.Empty).Trim();
    }

    [GeneratedRegex("<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex XmlTagRegex();

    private sealed record Metadata(string[] Names, string[]? Descriptions, string Text);
}
