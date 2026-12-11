namespace Monica.Configuration.Models;

/// <summary>The raw target values which would be restored by a unified-version rollback.</summary>
public sealed record ConfigurationUnifiedVersionApplyPreview
{
    public required long Version { get; init; }
    public IReadOnlyList<ConfigurationUnifiedVersionTargetChange> Targets { get; init; } = [];
    public IReadOnlyList<string> SkippedDefinitionKeys { get; init; } = [];
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    public bool CanApply => Issues.Count == 0;
}

public sealed record ConfigurationUnifiedVersionTargetChange
{
    public required string DefinitionKey { get; init; }
    public required string DisplayName { get; init; }
    public required string TargetSourceKey { get; init; }
    public string? CurrentRawJson { get; init; }
    public string? TargetRawJson { get; init; }
    public long? ExpectedVersion { get; init; }
    public string? ExpectedRevision { get; init; }
}
