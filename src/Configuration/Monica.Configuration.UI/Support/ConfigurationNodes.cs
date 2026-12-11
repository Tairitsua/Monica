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

    internal static ConfigurationStoredValue? ReadTarget(ConfigurationDefinitionState state, LogicalPath path)
    {
        if (state.TargetJson is null) return null;
        var value = ConfigurationComplexDraftDiff.Read(JsonNode.Parse(state.TargetJson), state.Definition.Root, path);
        return value.Exists ? ConfigurationStoredValue.FromJson(value.Json?.ToJsonString() ?? "null") : null;
    }

    internal static PendingChange CreateChange(ConfigurationDefinitionState state, ConfigurationNodeDefinition node, LogicalPath path,
        ConfigurationMutationKind kind, ConfigurationStoredValue value, ConfigurationStoredValue? old)
        => new()
        {
            DefinitionKey = state.Definition.DefinitionKey,
            DefinitionDisplayName = state.Definition.DisplayName,
            LogicalPath = path,
            NodeDisplayName = node.DisplayName ?? node.Name,
            MutationKind = kind,
            Value = value,
            OriginalValue = old,
            TargetKind = state.WriteTargetKind!.Value,
            TargetSourceKey = state.TargetSourceKey,
            ExpectedVersion = state.WriteTargetKind == ConfigurationMutationTargetKind.MonicaEffectiveStore ? state.EffectiveValueVersion ?? 0 : null,
            ExpectedRevision = state.TargetRevision,
            IsSensitive = ContainsSensitiveValue(Resolve(state.Definition.Root, path)),
            NodeKind = node.NodeKind,
            ValueKind = node.ValueKind,
            ReloadBehavior = node.ResolveEffectiveReloadBehavior(state.Definition)
        };
}
