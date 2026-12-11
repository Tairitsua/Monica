using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;

namespace Monica.Configuration.UI.Support;

/// <summary>Formats JSON for display and masks only fields marked sensitive in the current schema.</summary>
internal static class ConfigurationJsonDisplayFormatter
{
    public static JsonSerializerOptions ReadableJsonOptions { get; } = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Format(JsonNode? value, ConfigurationNodeDefinition? schema, string mask, bool showSensitiveValues = false)
        => Render(value?.DeepClone(), schema, mask, showSensitiveValues);

    public static string Format(string? json, ConfigurationNodeDefinition? schema, string mask, bool showSensitiveValues = false)
        => json is null ? "null" : Render(JsonNode.Parse(json), schema, mask, showSensitiveValues);

    internal static ConfigurationUnifiedVersionJsonDisplayPair Compare(string? before, string? after,
        ConfigurationNodeDefinition? schema, IStringLocalizer<ConfigurationUIResource> text, bool revealSensitive = false)
    {
        return Compare(before, after, schema, text["Console:Diff:Absent"].Value, revealSensitive);
    }

    internal static ConfigurationUnifiedVersionJsonDisplayPair Compare(string? before, string? after,
        ConfigurationNodeDefinition? schema, string absentLabel, bool revealSensitive = false)
    {
        var sensitive = ConfigurationNodes.ContainsSensitiveValue(schema);
        var oldText = before is null ? absentLabel : Format(before, schema, ConfigurationDisplayValue.Mask, revealSensitive);
        var newText = after is null ? absentLabel : Format(after, schema, ConfigurationDisplayValue.Mask, revealSensitive);
        return new(oldText, newText, sensitive && !revealSensitive && before != after, sensitive);
    }

    public static string FormatSourceFile(string rawContent, IReadOnlyList<ConfigurationDefinition> definitions,
        string redactedLabel, bool revealSensitive, out bool hasSensitiveContent)
    {
        hasSensitiveContent = false;
        if (string.IsNullOrWhiteSpace(rawContent)) return rawContent;
        JsonNode? root;
        try { root = JsonNode.Parse(rawContent, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException) { return rawContent; }
        var found = false;
        var formatted = Visit(root, string.Empty);
        hasSensitiveContent = found;
        return found && !revealSensitive ? formatted?.ToJsonString(ReadableJsonOptions) ?? "null" : rawContent;

        JsonNode? Visit(JsonNode? value, string path)
        {
            if (value is null) return null;
            if (HasContent(value) && definitions.Any(definition => definition.IsSensitiveConfigurationPath(path)))
            {
                found = true;
                return revealSensitive ? value : JsonValue.Create(redactedLabel);
            }
            if (value is JsonObject obj)
            {
                foreach (var (key, child) in obj.ToArray())
                {
                    var next = Visit(child, Join(path, key));
                    if (!ReferenceEquals(child, next)) obj[key] = next;
                }
            }
            else if (value is JsonArray array)
            {
                for (var index = 0; index < array.Count; index++)
                {
                    var child = array[index];
                    var next = Visit(child, Join(path, index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    if (!ReferenceEquals(child, next)) array[index] = next;
                }
            }
            return value;
        }
    }

    private static string Render(JsonNode? value, ConfigurationNodeDefinition? schema, string mask, bool reveal)
    {
        if (!reveal) value = Mask(value, schema, mask);
        return value?.ToJsonString(ReadableJsonOptions) ?? "null";
    }

    private static JsonNode? Mask(JsonNode? value, ConfigurationNodeDefinition? node, string mask)
    {
        if (value is null || node is null) return value;
        if (node.IsSensitive) return HasContent(value) ? JsonValue.Create(mask) : value;
        if (value is JsonObject obj)
        {
            foreach (var (key, child) in obj.ToArray())
            {
                var childNode = node.NodeKind == ConfigurationNodeKind.Dictionary ? node.DictionaryTemplate?.ValueTemplate
                    : node.Children.FirstOrDefault(candidate => string.Equals(candidate.Name, key, StringComparison.OrdinalIgnoreCase));
                var next = Mask(child, childNode, mask);
                if (!ReferenceEquals(child, next)) obj[key] = next;
            }
        }
        else if (value is JsonArray array && node.ListTemplate is { } list)
        {
            for (var index = 0; index < array.Count; index++)
            {
                var child = array[index];
                var next = Mask(child, list.ItemTemplate, mask);
                if (!ReferenceEquals(child, next)) array[index] = next;
            }
        }
        return value;
    }

    private static string Join(string parent, string child) => parent.Length == 0 ? child : $"{parent}:{child}";

    private static bool HasContent(JsonNode value) => value switch
    {
        JsonArray array => array.Count > 0,
        JsonObject obj => obj.Count > 0,
        JsonValue scalar when scalar.TryGetValue<string>(out var text) => text.Length > 0,
        _ => true
    };
}

internal sealed record ConfigurationUnifiedVersionJsonDisplayPair(
    string OriginText, string TargetText, bool HasHiddenChanges, bool HasSensitiveFields);
