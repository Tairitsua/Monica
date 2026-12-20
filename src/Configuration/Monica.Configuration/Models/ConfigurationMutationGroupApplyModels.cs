namespace Monica.Configuration.Models;

/// <summary>Requests a group of mutations against definitions' configured write targets.</summary>
public sealed record ConfigurationMutationGroupApplyRequest
{
    public required string Label { get; init; }
    public string? Reason { get; init; }
    internal ConfigurationMutationContext Context { get; init; } = new();
    public IReadOnlyList<ConfigurationMutationCommand> Commands { get; init; } = [];
}

/// <summary>One edit of the raw target document, addressed by logical path.</summary>
public sealed record ConfigurationMutationCommand
{
    public required string RequestId { get; init; }
    public required string DefinitionKey { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    public ConfigurationMutationKind MutationKind { get; init; }
    public ConfigurationStoredValue Value { get; init; } = ConfigurationStoredValue.Null;
    /// <summary>For Monica store documents, zero requires absence; positive values require an exact match; null disables the check.</summary>
    public long? ExpectedVersion { get; init; }
    /// <summary>For managed JSON files, the expected SHA-256 file revision; null disables the check.</summary>
    public string? ExpectedRevision { get; init; }
}

public sealed record ConfigurationMutationOutcome
{
    public required string RequestId { get; init; }
    public ConfigurationMutationOutcomeStatus Status { get; init; }
    public ConfigurationMutationResult? Result { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>Reports the physical commit boundary shared by one or more commands.</summary>
public sealed record ConfigurationMutationTargetOutcome
{
    public required string TargetSourceKey { get; init; }
    public required IReadOnlyList<string> RequestIds { get; init; }
    public ConfigurationMutationOutcomeStatus Status { get; init; }
    public string? ErrorMessage { get; init; }
    public bool IsConflict { get; init; }
}

/// <summary>Reports each physical target outcome and any failures after durable persistence.</summary>
public sealed record ConfigurationMutationGroupApplyResult
{
    public ConfigurationMutationGroupApplyStatus Status { get; init; }
    public ConfigurationMutationGroup? MutationGroup { get; init; }
    /// <summary>Structured findings from the single candidate-validation pass; present on validation rejection.</summary>
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    public IReadOnlyList<ConfigurationMutationOutcome> Outcomes { get; init; } = [];
    public IReadOnlyList<ConfigurationMutationTargetOutcome> TargetOutcomes { get; init; } = [];
    /// <summary>Durable changes may already be Applied when these side effects fail.</summary>
    public IReadOnlyList<ConfigurationPostCommitIssue> PostCommitIssues { get; init; } = [];
    public string? Message { get; init; }
}
