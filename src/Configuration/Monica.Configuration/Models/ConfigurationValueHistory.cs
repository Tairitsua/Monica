namespace Monica.Configuration.Models;

/// <summary>Audit record of one change to a definition's raw target value.</summary>
public sealed record ConfigurationValueHistory
{
    public required string HistoryId { get; init; }
    public required string DefinitionKey { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    public string? ConfigurationPath { get; init; }
    public ConfigurationMutationTargetKind TargetKind { get; init; }
    /// <summary>Stable logical identity of the target written by this history record.</summary>
    public required string TargetSourceKey { get; init; }
    public ConfigurationMutationKind MutationKind { get; init; }
    public ConfigurationValueState State { get; init; }
    public required ConfigurationStoredValue NewValue { get; init; }
    /// <summary>The preceding value, with null representing an absent path and a JSON null represented by ConfigurationStoredValue.Null.</summary>
    public ConfigurationStoredValue? OldValue { get; init; }
    public long Version { get; init; }
    public DateTimeOffset ModifiedTime { get; init; }
    public string? ModifierId { get; init; }
    public string? ModifierName { get; init; }
    public string? Reason { get; init; }
    public string? MutationGroupId { get; init; }
}
