namespace Monica.Configuration.Models;

/// <summary>
/// Defines a Monica-managed configuration aggregate rooted at an options type.
/// </summary>
public sealed record ConfigurationDefinition
{
    /// <summary>Gets value ownership. Startup definitions remain local and are never persisted or mutated.</summary>
    public ConfigurationKind Kind { get; init; } = ConfigurationKind.Managed;

    /// <summary>
    /// Gets the stable globally unique definition key.
    /// </summary>
    public required string DefinitionKey { get; init; }

    /// <summary>
    /// Gets the Microsoft configuration section used for options binding.
    /// </summary>
    public required string SectionPath { get; init; }

    /// <summary>
    /// Gets the display name shown in management tools.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the developer-facing description shown in management tools and generated documentation.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets the owning options type identity.
    /// </summary>
    public required string ClrTypeName { get; init; }

    /// <summary>
    /// Gets the assembly name of the project that declares this definition.
    /// </summary>
    public required string FromProject { get; init; }

    /// <summary>
    /// Gets a developer-defined category for grouping.
    /// </summary>
    public string? Category { get; init; }

    // The local binding plan lives with its scanned definition and never enters a wire model.
    internal Services.Support.ConfigurationObjectNodeDescriptor Binding { get; init; } = null!;

    /// <summary>
    /// Gets the default reload behavior for the definition.
    /// </summary>
    public ConfigurationReloadBehavior ReloadBehavior { get; init; } = ConfigurationReloadBehavior.Unknown;

    /// <summary>
    /// Gets the root node of the configuration schema tree.
    /// </summary>
    public required ConfigurationNodeDefinition Root { get; init; }

    /// <summary>
    /// Returns the impact of writing the addressed subtree without reading stored values.
    /// Returns null for a path outside this schema. Collection keys and indices resolve through templates.
    /// </summary>
    public ConfigurationChangeImpact? ResolveImpact(LogicalPath path) =>
        ConfigurationSchemaNavigator.ResolveNode(Root, path)?.Impact;

    /// <summary>
    /// Determines whether a flattened Microsoft configuration path is sensitive according to this definition,
    /// including sensitivity inherited from a declared ancestor. Path segments are matched case-insensitively.
    /// </summary>
    public bool IsSensitiveConfigurationPath(string configurationPath)
        => ResolveConfigurationPath(configurationPath, out var sensitive) is not null && sensitive;

    internal ConfigurationNodeDefinition? ResolveConfigurationPath(string configurationPath, out bool sensitive)
    {
        sensitive = false;
        var sectionSegments = SectionPath.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pathSegments = configurationPath.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (pathSegments.Length < sectionSegments.Length
            || !pathSegments.Take(sectionSegments.Length).SequenceEqual(sectionSegments, StringComparer.OrdinalIgnoreCase))
            return null;

        var current = Root;
        sensitive = current.IsSensitive;
        for (var index = sectionSegments.Length; index < pathSegments.Length; index++)
        {
            current = current.NodeKind switch
            {
                ConfigurationNodeKind.Object => current.Children.FirstOrDefault(child =>
                    string.Equals(child.Name, pathSegments[index], StringComparison.OrdinalIgnoreCase)),
                ConfigurationNodeKind.Dictionary => current.DictionaryTemplate?.ValueTemplate,
                ConfigurationNodeKind.List => current.ListTemplate?.ItemTemplate,
                _ => null
            };
            if (current is null) return null;
            sensitive |= current.IsSensitive;
        }

        return current;
    }
}
