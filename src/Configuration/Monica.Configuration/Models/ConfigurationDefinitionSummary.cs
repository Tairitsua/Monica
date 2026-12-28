namespace Monica.Configuration.Models;

/// <summary>
/// Lightweight configuration definition summary for list views.
/// </summary>
public sealed record ConfigurationDefinitionSummary
{
    /// <summary>Gets whether values belong to deployment inputs or the Monica managed store.</summary>
    public ConfigurationKind Kind { get; init; } = ConfigurationKind.Managed;

    /// <summary>Gets why the definition's values cannot be changed through Monica.</summary>
    public string? ReadOnlyReason => Kind == ConfigurationKind.Startup
        ? "Startup configuration is deployment-owned. Change deployment inputs and restart the process."
        : null;

    /// <summary>
    /// Gets the definition key.
    /// </summary>
    public required string DefinitionKey { get; init; }

    /// <summary>
    /// Gets the binding section path.
    /// </summary>
    public required string SectionPath { get; init; }

    /// <summary>
    /// Gets the display name.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the developer-facing description shown in management tools and generated documentation.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets the compact owning options type identity used for display and search.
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

    /// <summary>Managed values can be changed by an authorized operator.</summary>
    public bool CanMutate => Kind == ConfigurationKind.Managed;
}
