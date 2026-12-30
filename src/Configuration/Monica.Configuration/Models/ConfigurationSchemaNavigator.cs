namespace Monica.Configuration.Models;

/// <summary>
/// Resolves logical paths through configuration schemas.
/// </summary>
internal static class ConfigurationSchemaNavigator
{
    public static ConfigurationNodeDefinition? ResolveNode(
        ConfigurationNodeDefinition root,
        LogicalPath logicalPath) => ResolveNode(root, logicalPath, out _);

    public static ConfigurationNodeDefinition? ResolveNode(
        ConfigurationNodeDefinition root,
        LogicalPath logicalPath,
        out bool sensitive)
    {
        var current = root;
        sensitive = root.IsSensitive;
        foreach (var segment in logicalPath.Segments)
        {
            current = ResolveChild(current, segment);
            if (current is null) return null;
            sensitive |= current.IsSensitive;
        }
        return current;
    }

    /// <summary>
    /// Resolves a logical path to its schema node and canonical path.
    /// </summary>
    public static ConfigurationSchemaPathResolution? ResolvePath(
        ConfigurationNodeDefinition root,
        LogicalPath logicalPath)
    {
        var current = root;
        var canonicalSegments = new List<ConfigurationPathSegment>(logicalPath.Depth);
        foreach (var segment in logicalPath.Segments)
        {
            current = ResolveChild(current, segment);
            if (current is null)
            {
                return null;
            }

            canonicalSegments.Add(CanonicalizeSegment(segment, current));
        }

        return new ConfigurationSchemaPathResolution(
            current,
            new LogicalPath(canonicalSegments));
    }

    public static bool IsSensitivePath(
        ConfigurationNodeDefinition root,
        LogicalPath logicalPath) => ResolveNode(root, logicalPath, out var sensitive) is not null && sensitive;

    private static ConfigurationNodeDefinition? ResolveChild(
        ConfigurationNodeDefinition parent,
        ConfigurationPathSegment segment)
    {
        return segment switch
        {
            PropertySegment property => parent.Children.FirstOrDefault(child =>
                string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase)),
            DictionaryKeySegment => parent.DictionaryTemplate?.ValueTemplate,
            ListItemKeySegment or ListIndexSegment => parent.ListTemplate?.ItemTemplate,
            _ => null
        };
    }

    private static ConfigurationPathSegment CanonicalizeSegment(
        ConfigurationPathSegment requestedSegment,
        ConfigurationNodeDefinition resolvedNode)
    {
        return requestedSegment is PropertySegment
            ? new PropertySegment(resolvedNode.Name)
            : requestedSegment;
    }
}

/// <summary>One resolved schema node and its canonical path.</summary>
internal sealed record ConfigurationSchemaPathResolution(
    ConfigurationNodeDefinition Node,
    LogicalPath CanonicalPath);
