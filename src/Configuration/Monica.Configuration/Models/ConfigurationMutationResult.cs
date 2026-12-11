namespace Monica.Configuration.Models;

/// <summary>The durable outcome of an edit of the configured target document.</summary>
public sealed record ConfigurationMutationResult
{
    public required string DefinitionKey { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    public required string TargetSourceKey { get; init; }
    public long? NewVersion { get; init; }
    public string? NewRevision { get; init; }
    public DateTimeOffset ModifiedTime { get; init; }
    public bool RequiresRestart { get; init; }
    public IReadOnlyList<ConfigurationPostCommitIssue> PostCommitIssues { get; init; } = [];
}
