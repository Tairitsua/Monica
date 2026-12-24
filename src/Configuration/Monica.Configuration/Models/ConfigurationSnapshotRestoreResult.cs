namespace Monica.Configuration.Models;

/// <summary>
/// Describes the persisted outcome of a snapshot rollback operation.
/// All edits to known definitions commit together. Missing definitions are listed separately.
/// </summary>
public sealed record ConfigurationSnapshotRestoreResult
{
    /// <summary>
    /// Gets the snapshot that was applied.
    /// </summary>
    public required long SnapshotId { get; init; }

    /// <summary>
    /// Gets the mutation group created by the rollback.
    /// </summary>
    public ConfigurationMutationGroup? MutationGroup { get; init; }

    /// <summary>
    /// Gets the mutation results produced by applying captured definitions.
    /// </summary>
    public IReadOnlyList<ConfigurationMutationResult> Results { get; init; } = [];

    /// <summary>
    /// Gets the atomic group outcome and any post-commit reload or notification issues.
    /// </summary>
    public required ConfigurationMutationGroupApplyResult ApplyResult { get; init; }

    /// <summary>
    /// Gets the captured definition keys that were skipped because they are unknown to the current process.
    /// </summary>
    /// <remarks>
    /// Historical snapshots can outlive their definitions. Skipped definitions were not restored and
    /// operators must be able to see that the rollback does not cover them.
    /// </remarks>
    public IReadOnlyList<string> SkippedDefinitionKeys { get; init; } = [];
}
