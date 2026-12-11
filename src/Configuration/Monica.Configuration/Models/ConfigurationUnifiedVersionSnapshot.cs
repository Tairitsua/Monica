namespace Monica.Configuration.Models;

/// <summary>One version of the selected definitions' original target documents.</summary>
public sealed record ConfigurationUnifiedVersionSnapshot
{
    public required ConfigurationUnifiedVersionSummary Summary { get; init; }
    public IReadOnlyList<ConfigurationUnifiedVersionDefinitionSnapshot> Definitions { get; init; } = [];
}

/// <summary>A restorable document in a unified version, without runtime overrides or CLR defaults.</summary>
public sealed record ConfigurationUnifiedVersionDefinitionSnapshot
{
    public required string DefinitionKey { get; init; }
    public required string DisplayName { get; init; }
    public string? Category { get; init; }
    public required string TargetSourceKey { get; init; }
    /// <summary>Raw target JSON. Null represents a document that was absent at capture time.</summary>
    public string? RawJson { get; init; }
}
