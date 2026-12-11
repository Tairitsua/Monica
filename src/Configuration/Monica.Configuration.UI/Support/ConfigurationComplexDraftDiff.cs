using System.Text.Json.Nodes;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

/// <summary>Describes edits to the target's original JSON document.</summary>
internal static class ConfigurationComplexDraftDiff
{
    internal static IReadOnlyList<ConfigurationComplexDraftPatch> Compare(
        ConfigurationNodeDefinition scope, JsonNode? original, JsonNode? draft)
    {
        return Compare(scope, new ConfigurationDraftValue(true, original), new ConfigurationDraftValue(true, draft));
    }

    internal static IReadOnlyList<ConfigurationComplexDraftPatch> Compare(
        ConfigurationNodeDefinition scope, ConfigurationDraftValue original, ConfigurationDraftValue draft)
    {
        var patches = new List<ConfigurationComplexDraftPatch>();
        Collect(scope, scope.RelativePath, original, draft, patches);
        return patches.OrderBy(patch => patch.Path.ToCanonicalString(), StringComparer.Ordinal).ToArray();
    }

    internal static ConfigurationDraftValue Read(JsonNode? root, ConfigurationNodeDefinition scope, LogicalPath path)
    {
        var current = new ConfigurationDraftValue(true, root);
        var schema = scope;
        foreach (var segment in path.Segments.Skip(scope.RelativePath.Depth))
        {
            switch (segment)
            {
                case PropertySegment property when current.Json is JsonObject obj && schema.Children.FirstOrDefault(child =>
                    string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase)) is { } propertySchema:
                    current = ReadPropertyIgnoreCase(obj, property.Name);
                    schema = propertySchema;
                    break;
                case DictionaryKeySegment key when current.Json is JsonObject dictionary && schema.DictionaryTemplate is { } dictionaryTemplate:
                    current = ReadProperty(dictionary, key.Key);
                    schema = dictionaryTemplate.ValueTemplate;
                    break;
                case ListItemKeySegment key when current.Json is JsonArray keyed && schema.ListTemplate is { ItemKeyPropertyName: { } keyProperty } keyedTemplate:
                    var item = keyed.FirstOrDefault(candidate => string.Equals(ItemKey(candidate, keyProperty), key.ItemKey, StringComparison.Ordinal));
                    current = new(item is not null, item);
                    schema = keyedTemplate.ItemTemplate;
                    break;
                case ListIndexSegment index when current.Json is JsonArray array && schema.ListTemplate is { } listTemplate
                                                   && index.Index >= 0 && index.Index < array.Count:
                    current = new(true, array[index.Index]);
                    schema = listTemplate.ItemTemplate;
                    break;
                default:
                    return default;
            }

            if (!current.Exists) return default;
        }

        return current;
    }

    private static void Collect(ConfigurationNodeDefinition schema, LogicalPath path,
        ConfigurationDraftValue before, ConfigurationDraftValue after, List<ConfigurationComplexDraftPatch> patches)
    {
        if (before.Matches(after)) return;

        if (before.Json is JsonObject originalObject && after.Json is JsonObject draftObject)
        {
            if (schema.NodeKind == ConfigurationNodeKind.Object)
            {
                // Pass unrecognized submitted members to runtime validation as part of this fragment.
                if (draftObject.Select(pair => pair.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != draftObject.Count
                    || draftObject.Any(pair => !schema.Children.Any(child =>
                        string.Equals(child.Name, pair.Key, StringComparison.OrdinalIgnoreCase))))
                {
                    patches.Add(new(path, schema, before, after));
                    return;
                }
                foreach (var child in schema.Children)
                {
                    Collect(child, path.Append(new PropertySegment(child.Name)), ReadPropertyIgnoreCase(originalObject, child.Name),
                        ReadPropertyIgnoreCase(draftObject, child.Name), patches);
                }
                return;
            }

            if (schema.NodeKind == ConfigurationNodeKind.Dictionary && !schema.IsScalarCollection()
                && schema.DictionaryTemplate is { } dictionary)
            {
                foreach (var key in originalObject.Select(entry => entry.Key).Union(draftObject.Select(entry => entry.Key), StringComparer.Ordinal))
                {
                    Collect(dictionary.ValueTemplate, path.Append(new DictionaryKeySegment(key)), ReadProperty(originalObject, key),
                        ReadProperty(draftObject, key), patches);
                }
                return;
            }
        }

        if (before.Json is JsonArray originalList && after.Json is JsonArray draftList
            && schema.ListTemplate is { SupportsPerItemMutation: true, ItemKeyPropertyName: { } property } list
            && TryIndexItems(originalList, property, out var oldItems) && TryIndexItems(draftList, property, out var newItems))
        {
            // Keyed writes preserve existing relative order and append new items. A different order replaces the list.
            var writableOrder = oldItems.Keys.Where(newItems.ContainsKey).Concat(newItems.Keys.Where(key => !oldItems.ContainsKey(key)));
            if (writableOrder.SequenceEqual(newItems.Keys, StringComparer.Ordinal))
            {
                foreach (var key in oldItems.Keys.Union(newItems.Keys, StringComparer.Ordinal))
                {
                    var hasOriginal = oldItems.TryGetValue(key, out var original);
                    var hasDraft = newItems.TryGetValue(key, out var draft);
                    Collect(list.ItemTemplate, path.Append(new ListItemKeySegment(key)), new(hasOriginal, original),
                        new(hasDraft, draft), patches);
                }
                return;
            }
        }

        patches.Add(new(path, schema, before, after));
    }

    private static bool TryIndexItems(JsonArray list, string keyProperty, out Dictionary<string, JsonNode?> items)
    {
        items = new(StringComparer.Ordinal);
        foreach (var value in list)
        {
            if (ItemKey(value, keyProperty) is not { Length: > 0 } key || !items.TryAdd(key, value)) return false;
        }
        return true;
    }

    private static string? ItemKey(JsonNode? item, string property)
    {
        if (item is not JsonObject obj) return null;
        var entry = ReadPropertyIgnoreCase(obj, property);
        if (!entry.Exists || entry.Json is not JsonValue key) return null;
        return key.TryGetValue<string>(out var text) ? text : key.ToJsonString();
    }

    private static ConfigurationDraftValue ReadProperty(JsonObject obj, string key) =>
        new(obj.TryGetPropertyValue(key, out var value), value);

    private static ConfigurationDraftValue ReadPropertyIgnoreCase(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var exact)) return new(true, exact);
        foreach (var pair in obj)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return new(true, pair.Value);
            }
        }

        return default;
    }
}

/// <summary>Distinguishes a missing entry from a configuration value that is explicitly null.</summary>
internal readonly record struct ConfigurationDraftValue(bool Exists, JsonNode? Json)
{
    internal bool Matches(ConfigurationDraftValue other) => Exists == other.Exists && JsonNode.DeepEquals(Json, other.Json);
}

internal sealed record ConfigurationComplexDraftPatch(
    LogicalPath Path, ConfigurationNodeDefinition Schema, ConfigurationDraftValue Before, ConfigurationDraftValue After)
{
    internal ConfigurationMutationKind Kind => After.Exists ? ConfigurationMutationKind.Set : ConfigurationMutationKind.Remove;
}
