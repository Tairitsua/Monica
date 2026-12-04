using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationUnifiedVersionJsonFormatter
{
    public static ConfigurationUnifiedVersionJsonDisplayPair FormatComparisonForDisplay(
        string? originJson,
        string? targetJson,
        ConfigurationDefinition? definition,
        string sensitiveLabel,
        string hiddenLabel,
        string hiddenOriginChangeLabel,
        string hiddenTargetChangeLabel,
        bool revealSensitive = false,
        bool? revealDrifted = null)
    {
        return FormatNodeComparison(
            originJson,
            targetJson,
            definition?.Root,
            sensitiveLabel,
            hiddenLabel,
            hiddenOriginChangeLabel,
            hiddenTargetChangeLabel,
            revealSensitive,
            revealDrifted ?? revealSensitive);
    }

    internal static ConfigurationUnifiedVersionJsonDisplayPair FormatNodeComparison(
        string? originJson,
        string? targetJson,
        ConfigurationNodeDefinition? schema,
        string sensitiveLabel,
        string hiddenLabel,
        string hiddenOriginChangeLabel,
        string hiddenTargetChangeLabel,
        bool revealSensitive = false,
        bool revealDrifted = false,
        bool isAncestorSensitive = false)
    {
        var origin = Parse(originJson);
        var target = Parse(targetJson);

        if (schema is null || !origin.IsValid || !target.IsValid)
        {
            var hasDrifted = origin.Exists || target.Exists;
            if (revealDrifted)
            {
                string Display(ParsedJson value) => value.IsValid
                    ? FormatNode(value.Node, value.Exists)
                    : value.RawJson ?? "null";
                return new ConfigurationUnifiedVersionJsonDisplayPair(
                    Display(origin),
                    Display(target),
                    HasHiddenChanges: false,
                    HasSensitiveFields: false,
                    HasDriftedFields: hasDrifted);
            }

            return FormatFullyHiddenComparison(
                origin,
                target,
                hiddenLabel,
                hiddenOriginChangeLabel,
                hiddenTargetChangeLabel,
                hasDrifted);
        }

        var state = new FormatState();
        var formattedOrigin = origin.Exists
            ? RedactNode(
                origin.Node,
                target.Node,
                target.Exists,
                schema,
                isAncestorSensitive,
                sensitiveLabel,
                hiddenLabel,
                hiddenOriginChangeLabel,
                revealSensitive,
                revealDrifted,
                state)
            : null;
        var formattedTarget = target.Exists
            ? RedactNode(
                target.Node,
                origin.Node,
                origin.Exists,
                schema,
                isAncestorSensitive,
                sensitiveLabel,
                hiddenLabel,
                hiddenTargetChangeLabel,
                revealSensitive,
                revealDrifted,
                state)
            : null;

        return new ConfigurationUnifiedVersionJsonDisplayPair(
            FormatNode(formattedOrigin, origin.Exists),
            FormatNode(formattedTarget, target.Exists),
            state.HasHiddenChanges,
            state.HasSensitiveFields,
            state.HasDriftedFields);
    }

    private static ConfigurationUnifiedVersionJsonDisplayPair FormatFullyHiddenComparison(
        ParsedJson origin,
        ParsedJson target,
        string hiddenLabel,
        string hiddenOriginChangeLabel,
        string hiddenTargetChangeLabel,
        bool hasDrifted)
    {
        var hasHiddenChanges = !AreEquivalent(origin, target);
        return new ConfigurationUnifiedVersionJsonDisplayPair(
            FormatFullyHiddenValue(origin, hasHiddenChanges ? hiddenOriginChangeLabel : hiddenLabel),
            FormatFullyHiddenValue(target, hasHiddenChanges ? hiddenTargetChangeLabel : hiddenLabel),
            hasHiddenChanges,
            HasSensitiveFields: false,
            HasDriftedFields: hasDrifted);
    }

    private static string FormatFullyHiddenValue(ParsedJson value, string label)
    {
        return value.Exists ? JsonSerializer.Serialize(label) : "null";
    }

    private static JsonNode? RedactNode(
        JsonNode? node,
        JsonNode? counterpart,
        bool counterpartExists,
        ConfigurationNodeDefinition schema,
        bool isAncestorSensitive,
        string sensitiveLabel,
        string hiddenLabel,
        string changedLabel,
        bool revealSensitive,
        bool revealDrifted,
        FormatState state)
    {
        if (isAncestorSensitive || schema.IsSensitive)
        {
            var nodeHasContent = ConfigurationUiSensitivity.HasNonEmptyJson(node);
            var counterpartHasContent = counterpartExists && ConfigurationUiSensitivity.HasNonEmptyJson(counterpart);
            if (!nodeHasContent && !counterpartHasContent)
            {
                return node?.DeepClone();
            }

            state.HasSensitiveFields = true;
            if (revealSensitive)
            {
                return node?.DeepClone();
            }

            if (!nodeHasContent)
            {
                state.HasHiddenChanges = true;
                return node?.DeepClone();
            }

            return HideNode(
                node,
                counterpart,
                counterpartExists,
                sensitiveLabel,
                changedLabel,
                state);
        }

        return schema.NodeKind switch
        {
            ConfigurationNodeKind.Object when node is JsonObject jsonObject =>
                RedactObject(
                    jsonObject,
                    counterpart as JsonObject,
                    schema,
                    sensitiveLabel,
                    hiddenLabel,
                    changedLabel,
                    revealSensitive,
                    revealDrifted,
                    state),
            ConfigurationNodeKind.Dictionary when node is JsonObject dictionary
                                                  && schema.DictionaryTemplate is not null =>
                RedactDictionary(
                    dictionary,
                    counterpart as JsonObject,
                    schema.DictionaryTemplate.ValueTemplate,
                    sensitiveLabel,
                    hiddenLabel,
                    changedLabel,
                    revealSensitive,
                    revealDrifted,
                    state),
            ConfigurationNodeKind.List when node is JsonArray array
                                            && schema.ListTemplate is not null =>
                RedactList(
                    array,
                    counterpart as JsonArray,
                    schema.ListTemplate.ItemTemplate,
                    sensitiveLabel,
                    hiddenLabel,
                    changedLabel,
                    revealSensitive,
                    revealDrifted,
                    state),
            ConfigurationNodeKind.Scalar when node is JsonValue or null => node?.DeepClone(),
            ConfigurationNodeKind.Object or ConfigurationNodeKind.Dictionary or ConfigurationNodeKind.List when node is null => null,
            _ => HandleDriftedNode(
                node,
                counterpart,
                counterpartExists,
                hiddenLabel,
                changedLabel,
                revealDrifted,
                state)
        };
    }

    private static JsonNode? HandleDriftedNode(
        JsonNode? node,
        JsonNode? counterpart,
        bool counterpartExists,
        string hiddenLabel,
        string changedLabel,
        bool revealDrifted,
        FormatState state)
    {
        state.HasDriftedFields = true;
        if (revealDrifted)
        {
            return node?.DeepClone();
        }

        return HideNode(node, counterpart, counterpartExists, hiddenLabel, changedLabel, state);
    }

    private static JsonObject RedactObject(
        JsonObject jsonObject,
        JsonObject? counterpart,
        ConfigurationNodeDefinition schema,
        string sensitiveLabel,
        string hiddenLabel,
        string changedLabel,
        bool revealSensitive,
        bool revealDrifted,
        FormatState state)
    {
        var result = new JsonObject();
        foreach (var property in jsonObject)
        {
            var counterpartExists = TryGetProperty(counterpart, property.Key, out var counterpartValue);
            var child = schema.Children.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, property.Key, StringComparison.OrdinalIgnoreCase));

            result[property.Key] = child is null
                ? HandleDriftedNode(
                    property.Value,
                    counterpartValue,
                    counterpartExists,
                    hiddenLabel,
                    changedLabel,
                    revealDrifted,
                    state)
                : RedactNode(
                    property.Value,
                    counterpartValue,
                    counterpartExists,
                    child,
                    isAncestorSensitive: false,
                    sensitiveLabel,
                    hiddenLabel,
                    changedLabel,
                    revealSensitive,
                    revealDrifted,
                    state);
        }

        return result;
    }

    private static JsonObject RedactDictionary(
        JsonObject dictionary,
        JsonObject? counterpart,
        ConfigurationNodeDefinition valueSchema,
        string sensitiveLabel,
        string hiddenLabel,
        string changedLabel,
        bool revealSensitive,
        bool revealDrifted,
        FormatState state)
    {
        var result = new JsonObject();
        foreach (var property in dictionary)
        {
            var counterpartExists = TryGetProperty(counterpart, property.Key, out var counterpartValue);
            result[property.Key] = RedactNode(
                property.Value,
                counterpartValue,
                counterpartExists,
                valueSchema,
                isAncestorSensitive: false,
                sensitiveLabel,
                hiddenLabel,
                changedLabel,
                revealSensitive,
                revealDrifted,
                state);
        }

        return result;
    }

    private static JsonArray RedactList(
        JsonArray array,
        JsonArray? counterpart,
        ConfigurationNodeDefinition itemSchema,
        string sensitiveLabel,
        string hiddenLabel,
        string changedLabel,
        bool revealSensitive,
        bool revealDrifted,
        FormatState state)
    {
        var result = new JsonArray();
        for (var index = 0; index < array.Count; index++)
        {
            var counterpartExists = counterpart is not null && index < counterpart.Count;
            result.Add(RedactNode(
                array[index],
                counterpartExists ? counterpart![index] : null,
                counterpartExists,
                itemSchema,
                isAncestorSensitive: false,
                sensitiveLabel,
                hiddenLabel,
                changedLabel,
                revealSensitive,
                revealDrifted,
                state));
        }

        return result;
    }

    private static JsonNode HideNode(
        JsonNode? node,
        JsonNode? counterpart,
        bool counterpartExists,
        string hiddenLabel,
        string changedLabel,
        FormatState state)
    {
        var changed = !AreEquivalent(node, true, counterpart, counterpartExists);
        state.HasHiddenChanges |= changed;
        return JsonValue.Create(changed ? changedLabel : hiddenLabel)!;
    }

    private static bool TryGetProperty(JsonObject? jsonObject, string key, out JsonNode? value)
    {
        if (jsonObject is not null)
        {
            foreach (var property in jsonObject)
            {
                if (string.Equals(property.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private static bool AreEquivalent(ParsedJson left, ParsedJson right)
    {
        if (left.IsValid && right.IsValid)
        {
            return AreEquivalent(left.Node, left.Exists, right.Node, right.Exists);
        }

        return left.Exists == right.Exists
               && string.Equals(left.RawJson, right.RawJson, StringComparison.Ordinal);
    }

    private static bool AreEquivalent(
        JsonNode? left,
        bool leftExists,
        JsonNode? right,
        bool rightExists)
    {
        if (leftExists != rightExists)
        {
            return false;
        }

        if (!leftExists || left is null || right is null)
        {
            return !leftExists || left is null && right is null;
        }

        return ConfigurationPendingBaselineVerifier.NormalizedJsonOrderedEquals(left, right);
    }

    private static ParsedJson Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ParsedJson(false, true, null, json);
        }

        try
        {
            return new ParsedJson(true, true, JsonNode.Parse(json), json);
        }
        catch (JsonException)
        {
            return new ParsedJson(true, false, null, json);
        }
    }

    private static string FormatNode(JsonNode? node, bool exists)
    {
        return exists
            ? node?.ToJsonString(ConfigurationJsonDisplayFormatter.ReadableJsonOptions) ?? "null"
            : "null";
    }

    public static string VersionLabel(long version)
    {
        return string.Create(CultureInfo.InvariantCulture, $"v{version}");
    }

    private readonly record struct ParsedJson(bool Exists, bool IsValid, JsonNode? Node, string? RawJson);

    private sealed class FormatState
    {
        public bool HasHiddenChanges { get; set; }
        public bool HasSensitiveFields { get; set; }
        public bool HasDriftedFields { get; set; }
    }
}

internal sealed record ConfigurationUnifiedVersionJsonDisplayPair(
    string OriginText,
    string TargetText,
    bool HasHiddenChanges,
    bool HasSensitiveFields = false,
    bool HasDriftedFields = false);
