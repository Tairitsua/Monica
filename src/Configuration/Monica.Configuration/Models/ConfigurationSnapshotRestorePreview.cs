namespace Monica.Configuration.Models;

/// <summary>The raw target values which would be restored by a snapshot rollback.</summary>
public sealed record ConfigurationSnapshotRestorePreview
{
    /// <summary>Reviewed document revisions, including unchanged rows and absent keys (zero).</summary>
    public IReadOnlyDictionary<string, long> ExpectedVersions { get; init; } = new Dictionary<string, long>();
    public required long SnapshotId { get; init; }
    public IReadOnlyList<ConfigurationSnapshotTargetChange> Targets { get; init; } = [];
    public IReadOnlyList<string> SkippedDefinitionKeys { get; init; } = [];
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    /// <summary>Highest declared impact of the proposed writes, or null for an invalid or empty plan.</summary>
    public ConfigurationChangeImpact? Impact { get; init; }
    public bool CanApply => Issues.Count == 0;
}

public sealed record ConfigurationSnapshotTargetChange
{
    public required string DefinitionKey { get; init; }
    public required string DisplayName { get; init; }
    public string? CurrentRawJson { get; init; }
    public string? TargetRawJson { get; init; }
    public long? ExpectedVersion { get; init; }
}
