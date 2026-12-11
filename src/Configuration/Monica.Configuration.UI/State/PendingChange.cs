using Monica.Configuration.Models;

namespace Monica.Configuration.UI.State;

/// <summary>A draft addressed to the definition's configured write target.</summary>
public sealed record PendingChange
{
    public string RequestId => $"{DefinitionKey}|{LogicalPath.ToCanonicalString()}";
    public required string DefinitionKey { get; init; }
    public required string DefinitionDisplayName { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    public required string NodeDisplayName { get; init; }
    public ConfigurationMutationKind MutationKind { get; init; }
    public required ConfigurationStoredValue Value { get; init; }
    public ConfigurationStoredValue? OriginalValue { get; init; }
    public long? ExpectedVersion { get; init; }
    public string? ExpectedRevision { get; init; }
    public ConfigurationMutationTargetKind TargetKind { get; init; }
    public string? TargetSourceKey { get; init; }
    public bool IsSensitive { get; init; }
    public ConfigurationNodeKind NodeKind { get; init; }
    public ConfigurationValueKind? ValueKind { get; init; }
    public ConfigurationReloadBehavior ReloadBehavior { get; init; }

    internal ConfigurationMutationCommand ToCommand() => new()
    {
        RequestId = RequestId, DefinitionKey = DefinitionKey, LogicalPath = LogicalPath,
        MutationKind = MutationKind, Value = Value, ExpectedVersion = ExpectedVersion, ExpectedRevision = ExpectedRevision
    };
}
