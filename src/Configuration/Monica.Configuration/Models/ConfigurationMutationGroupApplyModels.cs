namespace Monica.Configuration.Models;

/// <summary>Requests one atomic store commit for a group of configuration edits.</summary>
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
    /// <summary>Zero requires absence. A positive version must match the stored document. Null uses the version read during preparation.</summary>
    public long? ExpectedVersion { get; init; }
}

public sealed record ConfigurationMutationOutcome
{
    public required string RequestId { get; init; }
    public ConfigurationMutationOutcomeStatus Status { get; init; }
    public ConfigurationMutationResult? Result { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>Reports one atomic outcome, per-command details and any failures after durable persistence.</summary>
public sealed record ConfigurationMutationGroupApplyResult
{
    public ConfigurationMutationGroupApplyStatus Status { get; init; }
    public ConfigurationMutationGroup? MutationGroup { get; init; }
    /// <summary>Structured findings from the single candidate-validation pass; present on validation rejection.</summary>
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    public IReadOnlyList<ConfigurationMutationOutcome> Outcomes { get; init; } = [];
    /// <summary>Highest impact of committed commands, or null when no command committed.</summary>
    public ConfigurationChangeImpact? Impact => Outcomes.Max(outcome => outcome.Result?.Impact);
    /// <summary>Durable changes may already be Applied when these side effects fail.</summary>
    public IReadOnlyList<ConfigurationPostCommitIssue> PostCommitIssues { get; init; } = [];
    public string? Message { get; init; }
}
