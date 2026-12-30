namespace Monica.Configuration.Models;

/// <summary>The durable outcome of an edit of the configured target document.</summary>
public sealed record ConfigurationMutationResult
{
    public required string DefinitionKey { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    public long? NewVersion { get; init; }
    public DateTimeOffset ModifiedTime { get; init; }
    /// <summary>Impact of writing the addressed subtree, independent of post-commit issues.</summary>
    public required ConfigurationChangeImpact Impact { get; init; }
    public IReadOnlyList<ConfigurationPostCommitIssue> PostCommitIssues { get; init; } = [];
}
