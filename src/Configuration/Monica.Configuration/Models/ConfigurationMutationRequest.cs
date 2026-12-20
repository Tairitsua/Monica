namespace Monica.Configuration.Models;

/// <summary>Requests one edit, with the version or file revision observed by the caller.</summary>
public sealed record ConfigurationMutationRequest
{
    public required string DefinitionKey { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    public ConfigurationMutationKind MutationKind { get; init; }
    public ConfigurationStoredValue Value { get; init; } = ConfigurationStoredValue.Null;
    /// <summary>Zero requires a missing store document; a positive value must match exactly; null disables the precondition.</summary>
    public long? ExpectedVersion { get; init; }
    /// <summary>The expected SHA-256 managed-file revision. Null disables the precondition.</summary>
    public string? ExpectedRevision { get; init; }
    /// <summary>Operator-supplied reason. The server captures the caller when authorizing the write.</summary>
    public string? Reason { get; init; }
}
