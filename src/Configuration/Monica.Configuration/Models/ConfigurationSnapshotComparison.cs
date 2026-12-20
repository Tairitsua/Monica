namespace Monica.Configuration.Models;

/// <summary>
/// Describes the difference between two configuration snapshots.
/// </summary>
public sealed record ConfigurationSnapshotComparison
{
    /// <summary>
    /// Gets the origin snapshot.
    /// </summary>
    public required ConfigurationSnapshotDetail Origin { get; init; }

    /// <summary>
    /// Gets the target snapshot.
    /// </summary>
    public required ConfigurationSnapshotDetail Target { get; init; }

    /// <summary>
    /// Gets per-definition changes between the snapshots.
    /// </summary>
    public IReadOnlyList<ConfigurationSnapshotDefinitionChange> Changes { get; init; } = [];
}

/// <summary>
/// Describes one definition's change between two configuration snapshots.
/// </summary>
public sealed record ConfigurationSnapshotDefinitionChange
{
    /// <summary>
    /// Gets the definition key.
    /// </summary>
    public required string DefinitionKey { get; init; }

    /// <summary>
    /// Gets the display name from the target snapshot when possible.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the origin JSON payload, or null when the definition did not exist in the origin snapshot.
    /// </summary>
    public string? OriginJson { get; init; }

    /// <summary>
    /// Gets the target JSON payload, or null when the definition did not exist in the target snapshot.
    /// </summary>
    public string? TargetJson { get; init; }

    /// <summary>
    /// Gets the change kind.
    /// </summary>
    public ConfigurationSnapshotDefinitionChangeKind ChangeKind { get; init; }
}

/// <summary>
/// Describes how a definition changed between snapshots.
/// </summary>
public enum ConfigurationSnapshotDefinitionChangeKind
{
    /// <summary>
    /// The definition was added in the target snapshot.
    /// </summary>
    Added,

    /// <summary>
    /// The definition was removed from the target snapshot.
    /// </summary>
    Removed,

    /// <summary>
    /// The definition exists in both snapshots but its JSON changed.
    /// </summary>
    Modified
}
