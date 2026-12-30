using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationNodes
{
    internal static bool SameDefinition(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static bool Contains(LogicalPath scope, LogicalPath path) =>
        scope.Depth <= path.Depth && scope.Segments.SequenceEqual(path.Segments.Take(scope.Depth));

    internal static ConfigurationNodeDefinition? Resolve(ConfigurationNodeDefinition? root, LogicalPath path)
    {
        var node = root;
        var sensitive = node?.IsSensitive == true;
        foreach (var segment in path.Segments)
        {
            if (node is null) return null;
            node = Child(node, segment);
            sensitive |= node?.IsSensitive == true;
        }
        return node is { IsSensitive: false } && sensitive ? node with { IsSensitive = true } : node;
    }

    internal static ConfigurationNodeDefinition? Child(ConfigurationNodeDefinition node, ConfigurationPathSegment segment) => segment switch
    {
        PropertySegment property => node.Children.FirstOrDefault(child =>
            string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase)),
        DictionaryKeySegment => node.DictionaryTemplate?.ValueTemplate,
        ListIndexSegment or ListItemKeySegment => node.ListTemplate?.ItemTemplate,
        _ => null
    };

    internal static IEnumerable<ConfigurationNodeDefinition> Enumerate(ConfigurationNodeDefinition node)
    {
        yield return node;
        foreach (var child in node.Children)
        foreach (var nested in Enumerate(child))
            yield return nested;
    }

    internal static bool ContainsSensitiveValue(ConfigurationNodeDefinition? node) =>
        node is not null && (node.IsSensitive || node.Children.Any(ContainsSensitiveValue)
            || ContainsSensitiveValue(node.DictionaryTemplate?.ValueTemplate) || ContainsSensitiveValue(node.ListTemplate?.ItemTemplate));

    // Source and debug links use Microsoft configuration paths. History links use canonical logical paths.
    internal static LogicalPath? InspectionPath(ConfigurationDefinitionState state, string focus)
    {
        var match = state.EffectiveValues.FirstOrDefault(value =>
            string.Equals(value.ConfigurationPath, focus, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match.LogicalPath;

        var prefix = state.Definition.SectionPath + ":";
        if (!focus.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            try { return LogicalPath.Parse(focus); }
            catch (FormatException) { return null; }
        }

        var node = state.Definition.Root;
        var path = LogicalPath.Root;
        foreach (var key in focus[prefix.Length..].Split(':'))
        {
            ConfigurationPathSegment? segment = node.NodeKind switch
            {
                ConfigurationNodeKind.Object => new PropertySegment(key),
                ConfigurationNodeKind.Dictionary => new DictionaryKeySegment(key),
                ConfigurationNodeKind.List when int.TryParse(key, out var index) && index >= 0 => new ListIndexSegment(index),
                _ => null
            };
            if (segment is null || Child(node, segment) is not { } next) return null;
            node = next;
            path = path.Append(segment is PropertySegment ? new PropertySegment(node.Name) : segment);
        }
        return path;
    }

    internal static ConfigurationStoredValue? ReadTarget(ConfigurationDefinitionState state, LogicalPath path)
    {
        if (state.TargetJson is null) return null;
        var value = ConfigurationComplexDraftDiff.Read(JsonNode.Parse(state.TargetJson), state.Definition.Root, path);
        return value.Exists ? ConfigurationStoredValue.FromJson(value.Json?.ToJsonString() ?? "null") : null;
    }

    internal static PendingChange CreateChange(ConfigurationDefinitionState state, ConfigurationNodeDefinition node, LogicalPath path,
        ConfigurationMutationKind kind, ConfigurationStoredValue value, ConfigurationStoredValue? old)
    {
        var resolved = Resolve(state.Definition.Root, path);
        return new()
        {
            DefinitionKey = state.Definition.DefinitionKey,
            DefinitionDisplayName = state.Definition.DisplayName,
            LogicalPath = path,
            NodeDisplayName = node.DisplayName ?? node.Name,
            MutationKind = kind,
            Value = value,
            OriginalValue = old,
            ExpectedVersion = state.EffectiveValueVersion ?? 0,
            IsSensitive = ContainsSensitiveValue(resolved),
            NodeKind = node.NodeKind,
            ValueKind = node.ValueKind,
            Impact = resolved?.Impact
        };
    }
}
