namespace Monica.Configuration.EfCore.Entities;

/// <summary>One audit row for a mutation of a raw target document.</summary>
public sealed class ConfigurationValueHistoryEntity
{
    public string HistoryId { get; set; } = "";
    public string DefinitionKey { get; set; } = "";
    public string LogicalPath { get; set; } = "";
    public string? ConfigurationPath { get; set; }
    public string TargetKind { get; set; } = "";
    public string TargetSourceKey { get; set; } = "";
    public string MutationKind { get; set; } = "";
    public string State { get; set; } = "";
    public string? OldValueJson { get; set; }
    public string NewValueJson { get; set; } = "null";
    public long Version { get; set; }
    public DateTime ModifiedTime { get; set; }
    public string? ModifierId { get; set; }
    public string? ModifierName { get; set; }
    public string? Reason { get; set; }
    public string? MutationGroupId { get; set; }
}
