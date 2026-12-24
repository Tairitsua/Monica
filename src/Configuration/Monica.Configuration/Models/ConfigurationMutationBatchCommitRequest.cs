namespace Monica.Configuration.Models;

/// <summary>All document and audit changes committed atomically by the Monica Store.</summary>
public sealed record ConfigurationMutationBatchCommitRequest
{
    public required ConfigurationMutationGroup MutationGroup { get; init; }
    public IReadOnlyList<ConfigurationMutationBatchCommitItem> Items { get; init; } = [];
    /// <summary>Also checks unchanged documents observed during review. Zero requires an absent row.</summary>
    public IReadOnlyDictionary<string, long> ExpectedVersions { get; init; } = new Dictionary<string, long>();

    /// <summary>When provided, capture every selected document in this transaction.</summary>
    public ConfigurationSnapshotWrite? Snapshot { get; init; }
}

public sealed record ConfigurationMutationBatchCommitItem
{
    public required ConfigurationEffectiveValueSaveRequest SaveRequest { get; init; }
    public required IReadOnlyList<ConfigurationValueHistory> Histories { get; init; }
}

public sealed record ConfigurationMutationBatchCommitResult
{
    public required ConfigurationMutationGroup MutationGroup { get; init; }
    public IReadOnlyDictionary<string, ConfigurationEffectiveValueDocument?> Documents { get; init; } =
        new Dictionary<string, ConfigurationEffectiveValueDocument?>(StringComparer.OrdinalIgnoreCase);
}
