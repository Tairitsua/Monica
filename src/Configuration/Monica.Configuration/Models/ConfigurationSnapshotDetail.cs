namespace Monica.Configuration.Models;

/// <summary>The selected definitions' original target documents at capture time.</summary>
public sealed record ConfigurationSnapshotDetail
{
    public required ConfigurationSnapshotSummary Summary { get; init; }
    public IReadOnlyList<ConfigurationSnapshotDocument> Definitions { get; init; } = [];
}

/// <summary>A restorable document in a snapshot, without runtime overrides or CLR defaults.</summary>
public sealed record ConfigurationSnapshotDocument
{
    public required string DefinitionKey { get; init; }
    public required string DisplayName { get; init; }
    public string? Category { get; init; }
    public required string TargetSourceKey { get; init; }
    /// <summary>Raw target JSON. Null represents a document that was absent at capture time.</summary>
    public string? RawJson { get; init; }
}
