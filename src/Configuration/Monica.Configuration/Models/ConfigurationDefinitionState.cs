namespace Monica.Configuration.Models;

/// <summary>
/// Provides one configuration definition and its effective values.
/// </summary>
public sealed record ConfigurationDefinitionState
{
    /// <summary>Whether the configured write target currently has no document.</summary>
    public bool IsUnpersisted { get; init; }

    /// <summary>Gets the process-local Startup admission outcome, or null for Managed settings.</summary>
    public ConfigurationStartupStatus? StartupStatus { get; init; }

    /// <summary>Gets aggregate deployment candidate validation and restart state for a Startup definition.</summary>
    public ConfigurationStartupCandidate? StartupCandidate { get; init; }

    /// <summary>
    /// Gets the complete definition that describes the returned values.
    /// </summary>
    public required ConfigurationDefinition Definition { get; init; }

    /// <summary>
    /// Gets the persisted effective-value document version observed while building this state, or null when no
    /// persisted document exists.
    /// </summary>
    public long? EffectiveValueVersion { get; init; }

    /// <summary>The configured physical destination; null for Startup definitions.</summary>
    public ConfigurationMutationTargetKind? WriteTargetKind { get; init; }

    /// <summary>The stable logical identity of that destination.</summary>
    public string? TargetSourceKey { get; init; }

    /// <summary>The observed content revision of a managed JSON file.</summary>
    public string? TargetRevision { get; init; }

    /// <summary>The target's own JSON projected to the current schema, with omissions preserved. Null means absent.</summary>
    public string? TargetJson { get; init; }

    /// <summary>
    /// Gets effective values for every statically declared non-root schema node in preorder.
    /// Aggregate values contain their original data, including sensitive descendants.
    /// </summary>
    public IReadOnlyList<ConfigurationEffectiveValue> EffectiveValues { get; init; } = [];
}
