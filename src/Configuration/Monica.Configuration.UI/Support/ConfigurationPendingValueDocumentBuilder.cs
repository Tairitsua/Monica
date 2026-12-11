using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Support;

/// <summary>Applies staged edits to a local copy of the target document for editing and diff display.</summary>
internal static class ConfigurationPendingValueDocumentBuilder
{
    public static JsonNode? Build(ConfigurationNodeDefinition scope, string definitionKey, string? targetJson, IReadOnlyList<PendingChange> changes) =>
        Apply(scope, definitionKey, targetJson, changes).Json;

    internal static ConfigurationDraftValue Apply(ConfigurationNodeDefinition scope, string definitionKey, string? targetJson,
        IReadOnlyList<PendingChange> changes)
    {
        var result = new ConfigurationDraftValue(targetJson is not null, targetJson is null ? null : JsonNode.Parse(targetJson));
        foreach (var change in changes.Where(change => IsInScope(change, definitionKey, scope.RelativePath)))
        {
            var value = change.MutationKind == ConfigurationMutationKind.Remove
                ? default : new ConfigurationDraftValue(true, JsonNode.Parse(change.Value.Json));
            var relative = change.LogicalPath.Segments.Skip(scope.RelativePath.Depth).ToArray();
            result = Patch(scope, result, relative, 0, value);
        }
        return result;
    }

    internal static bool IsInScope(PendingChange change, string definitionKey, LogicalPath path) =>
        ConfigurationNodes.SameDefinition(change.DefinitionKey, definitionKey) && ConfigurationNodes.Contains(path, change.LogicalPath);

    internal static JsonNode CreateDefaultJsonFor(ConfigurationNodeDefinition node) => node.NodeKind switch
    {
        ConfigurationNodeKind.List => new JsonArray(),
        ConfigurationNodeKind.Object or ConfigurationNodeKind.Dictionary => new JsonObject(),
        _ => JsonValue.Create(string.Empty)!
    };

    private static ConfigurationDraftValue Patch(ConfigurationNodeDefinition schema, ConfigurationDraftValue current,
        IReadOnlyList<ConfigurationPathSegment> segments, int offset, ConfigurationDraftValue value)
    {
        if (offset == segments.Count) return value;
        if (current.Json is null && !value.Exists) return current;
        var segment = segments[offset];
        var childSchema = ConfigurationNodes.Child(schema, segment);
        if (childSchema is null) return current;
        var container = current.Json ?? CreateDefaultJsonFor(schema);
        if (container is JsonObject obj)
        {
            var key = segment is PropertySegment
                ? obj.Select(pair => pair.Key).FirstOrDefault(key => string.Equals(key, segment.Value, StringComparison.OrdinalIgnoreCase)) ?? segment.Value
                : segment.Value;
            var before = new ConfigurationDraftValue(obj.TryGetPropertyValue(key, out var child), child);
            var after = Patch(childSchema, before, segments, offset + 1, value);
            if (!after.Exists) obj.Remove(key);
            else if (!before.Exists || !ReferenceEquals(child, after.Json)) obj[key] = after.Json;
        }
        else if (container is JsonArray array && segment is ListItemKeySegment itemKey)
        {
            var property = schema.ListTemplate!.ItemKeyPropertyName!;
            var index = Enumerable.Range(0, array.Count).FirstOrDefault(index =>
                array[index] is JsonObject item && string.Equals(item[property]?.ToString(), itemKey.ItemKey, StringComparison.OrdinalIgnoreCase), -1);
            var child = index < 0 ? null : array[index];
            var after = Patch(childSchema, new(index >= 0, child), segments, offset + 1, value);
            if (!after.Exists)
            {
                if (index >= 0) array.RemoveAt(index);
            }
            else if (index < 0)
            {
                if (after.Json is JsonObject item && !item.ContainsKey(property)) item[property] = itemKey.ItemKey;
                array.Add(after.Json);
            }
            else if (!ReferenceEquals(child, after.Json)) array[index] = after.Json;
        }
        return new(true, container);
    }
}
