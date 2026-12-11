namespace Monica.Configuration.Models;

/// <summary>All document and audit changes committed atomically by the Monica Store.</summary>
public sealed record ConfigurationMutationBatchCommitRequest
{
    public required ConfigurationMutationGroup MutationGroup { get; init; }
    public IReadOnlyList<ConfigurationMutationBatchCommitItem> Items { get; init; } = [];
    /// <summary>Audit rows for independently committed JSON targets sharing this mutation group.</summary>
    public IReadOnlyList<ConfigurationValueHistory> Histories { get; init; } = [];
}

public sealed record ConfigurationMutationBatchCommitItem
{
    public required IReadOnlyList<string> RequestIds { get; init; }
    public required ConfigurationEffectiveValueSaveRequest SaveRequest { get; init; }
    public required IReadOnlyList<ConfigurationValueHistory> Histories { get; init; }
}

public sealed record ConfigurationMutationBatchCommitResult
{
    public required ConfigurationMutationGroup MutationGroup { get; init; }
    public IReadOnlyDictionary<string, ConfigurationEffectiveValueDocument?> Documents { get; init; } =
        new Dictionary<string, ConfigurationEffectiveValueDocument?>(StringComparer.OrdinalIgnoreCase);
}
