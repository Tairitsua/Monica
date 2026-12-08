using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.UI.Localization;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationJsonDisplayFormatter
{
    private static readonly JsonDocumentOptions PermissiveDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static JsonSerializerOptions ReadableJsonOptions { get; } = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Format(
        JsonNode? node,
        ConfigurationNodeDefinition schema,
        string redactedLabel,
        bool showSensitiveValues = false,
        bool isAncestorSensitive = false)
    {
        return FormatWithMetadata(node, schema, redactedLabel, showSensitiveValues, isAncestorSensitive, out _);
    }

    public static string Format(
        string? json,
        ConfigurationNodeDefinition schema,
        string redactedLabel,
        bool showSensitiveValues = false,
        bool isAncestorSensitive = false)
    {
        return FormatWithMetadata(ParseJson(json), schema, redactedLabel, showSensitiveValues, isAncestorSensitive, out _);
    }

    public static string FormatWithMetadata(
        string? json,
        ConfigurationNodeDefinition schema,
        string redactedLabel,
        bool showSensitiveValues,
        bool isAncestorSensitive,
        out bool hasSensitiveContent)
    {
        return FormatWithMetadata(ParseJson(json), schema, redactedLabel, showSensitiveValues, isAncestorSensitive, out hasSensitiveContent);
    }

    public static string FormatWithMetadata(
        JsonNode? node,
        ConfigurationNodeDefinition schema,
        string redactedLabel,
        bool showSensitiveValues,
        bool isAncestorSensitive,
        out bool hasSensitiveContent)
    {
        hasSensitiveContent = false;
        var normalized = ConfigurationRegexTextCodec.NormalizeJsonNode(schema, node);
        var formatted = RedactSensitive(normalized, schema, redactedLabel, isAncestorSensitive, showSensitiveValues, ref hasSensitiveContent);
        return formatted?.ToJsonString(ReadableJsonOptions) ?? "null";
    }

    /// <summary>
    /// Formats a raw JSON configuration source file by masking all known sensitive paths across all active definitions
    /// using case-insensitive section and property matching.
    /// </summary>
    public static string FormatSourceFile(
        string rawContent,
        IReadOnlyList<ConfigurationDefinition> definitions,
        string redactedLabel,
        bool revealSensitive,
        out bool hasSensitiveContent)
    {
        hasSensitiveContent = false;
        if (string.IsNullOrWhiteSpace(rawContent) || definitions.Count == 0)
        {
            return rawContent;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(rawContent, documentOptions: PermissiveDocumentOptions);
        }
        catch (JsonException)
        {
            hasSensitiveContent = true;
            return revealSensitive ? rawContent : redactedLabel;
        }

        root = RedactSourceNode(root, string.Empty, definitions, redactedLabel, revealSensitive, ref hasSensitiveContent);
        return !revealSensitive && hasSensitiveContent
            ? root?.ToJsonString(ReadableJsonOptions) ?? "null"
            : rawContent;
    }

    internal static ConfigurationUnifiedVersionJsonDisplayPair Compare(
        string? before,
        string? after,
        ConfigurationNodeDefinition? schema,
        IStringLocalizer<ConfigurationUIResource> text,
        bool revealSensitive = false,
        bool revealDrifted = false,
        bool isAncestorSensitive = false)
    {
        string? Normalize(string? json) => json is null || schema is null
            ? json
            : ConfigurationRegexTextCodec.NormalizeJsonNode(schema, ParseJson(json))?.ToJsonString() ?? "null";

        return ConfigurationUnifiedVersionJsonFormatter.FormatNodeComparison(
            Normalize(before),
            Normalize(after),
            schema,
            text["State:Value:Sensitive"],
            text["State:Value:SchemaRemoved"],
            text["State:Value:HiddenBeforeChange"],
            text["State:Value:HiddenAfterChange"],
            revealSensitive,
            revealDrifted,
            isAncestorSensitive);
    }

    private static JsonNode? RedactSourceNode(JsonNode? node, string path,
        IReadOnlyList<ConfigurationDefinition> definitions, string redactedLabel, bool revealSensitive,
        ref bool hasSensitiveContent)
    {
        if (node is null) return null;
        if (definitions.Any(definition => definition.IsSensitiveConfigurationPath(path)))
        {
            if (!ConfigurationUiSensitivity.HasNonEmptyJson(node)) return node;
            hasSensitiveContent = true;
            return revealSensitive ? node : JsonValue.Create(redactedLabel);
        }

        // The configuration provider concatenates object keys (including embedded colons) and array indices.
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj.ToArray())
            {
                var child = RedactSourceNode(value, Join(path, key), definitions, redactedLabel, revealSensitive, ref hasSensitiveContent);
                if (!ReferenceEquals(child, value)) obj[key] = child;
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                var value = array[index];
                var child = RedactSourceNode(value, Join(path, index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    definitions, redactedLabel, revealSensitive, ref hasSensitiveContent);
                if (!ReferenceEquals(child, value)) array[index] = child;
            }
        }

        return node;
    }

    private static string Join(string parent, string key) => parent.Length == 0 ? key : $"{parent}:{key}";

    private static JsonNode? RedactSensitive(
        JsonNode? node,
        ConfigurationNodeDefinition schema,
        string redactedLabel,
        bool isAncestorSensitive,
        bool revealSensitive,
        ref bool hasSensitiveContent)
    {
        if (node is null)
        {
            return null;
        }

        if (isAncestorSensitive || schema.IsSensitive)
        {
            if (!ConfigurationUiSensitivity.HasNonEmptyJson(node))
            {
                return node;
            }

            hasSensitiveContent = true;
            return revealSensitive ? node : JsonValue.Create(redactedLabel);
        }

        switch (node)
        {
            case JsonObject jsonObject when schema.NodeKind == ConfigurationNodeKind.Object:
                RedactObject(jsonObject, schema, redactedLabel, revealSensitive, ref hasSensitiveContent);
                break;
            case JsonObject jsonObject when schema.NodeKind == ConfigurationNodeKind.Dictionary && schema.DictionaryTemplate is not null:
                RedactDictionary(jsonObject, schema.DictionaryTemplate.ValueTemplate, redactedLabel, revealSensitive, ref hasSensitiveContent);
                break;
            case JsonArray jsonArray when schema.NodeKind == ConfigurationNodeKind.List && schema.ListTemplate is not null:
                RedactList(jsonArray, schema.ListTemplate.ItemTemplate, redactedLabel, revealSensitive, ref hasSensitiveContent);
                break;
        }

        return node;
    }

    private static void RedactObject(
        JsonObject jsonObject,
        ConfigurationNodeDefinition schema,
        string redactedLabel,
        bool revealSensitive,
        ref bool hasSensitiveContent)
    {
        foreach (var pair in jsonObject.ToArray())
        {
            var child = schema.Children.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, pair.Key, StringComparison.OrdinalIgnoreCase));
            if (child is null)
            {
                continue;
            }

            var redacted = RedactSensitive(pair.Value, child, redactedLabel, isAncestorSensitive: false, revealSensitive, ref hasSensitiveContent);
            if (!ReferenceEquals(pair.Value, redacted))
            {
                jsonObject[pair.Key] = redacted;
            }
        }
    }

    private static void RedactDictionary(
        JsonObject jsonObject,
        ConfigurationNodeDefinition valueSchema,
        string redactedLabel,
        bool revealSensitive,
        ref bool hasSensitiveContent)
    {
        foreach (var pair in jsonObject.ToArray())
        {
            var redacted = RedactSensitive(pair.Value, valueSchema, redactedLabel, isAncestorSensitive: false, revealSensitive, ref hasSensitiveContent);
            if (!ReferenceEquals(pair.Value, redacted))
            {
                jsonObject[pair.Key] = redacted;
            }
        }
    }

    private static void RedactList(
        JsonArray jsonArray,
        ConfigurationNodeDefinition itemSchema,
        string redactedLabel,
        bool revealSensitive,
        ref bool hasSensitiveContent)
    {
        for (var index = 0; index < jsonArray.Count; index++)
        {
            var current = jsonArray[index];
            var redacted = RedactSensitive(current, itemSchema, redactedLabel, isAncestorSensitive: false, revealSensitive, ref hasSensitiveContent);
            if (!ReferenceEquals(current, redacted))
            {
                jsonArray[index] = redacted;
            }
        }
    }

    private static JsonNode? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }
}
