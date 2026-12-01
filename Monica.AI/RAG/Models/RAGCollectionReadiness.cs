using Monica.AI.KnowledgeBase.Models;
using KnowledgeBaseModel = Monica.AI.KnowledgeBase.Models.KnowledgeBase;

namespace Monica.AI.RAG.Models;

/// <summary>A captured collection inventory and representative vector evidence for operational workbenches.</summary>
/// <param name="Collection">Collection metadata. Document and chunk totals can be read from <paramref name="Documents"/>.</param>
/// <param name="Documents">Recorded source and current queue state, including lookup-only documents.</param>
/// <param name="Validation">Boundary samples of indexed vectors when validation ran and supplied evidence.</param>
/// <param name="ValidationError">Failure details when the vector sample could not be collected.</param>
/// <param name="VectorStoreUnavailable">Whether the validation failure was attributed to the vector store.</param>
/// <param name="BatchConcurrency">Effective concurrency of an active host batch, or null when no batch is active.</param>
public sealed record RAGCollectionReadiness(
    KnowledgeBaseModel Collection,
    IReadOnlyList<DocumentQueueItem> Documents,
    KnowledgeBaseVectorValidationResult? Validation,
    string? ValidationError,
    bool VectorStoreUnavailable,
    int? BatchConcurrency)
{
    /// <summary>Whether a batch was active when the collection was observed.</summary>
    public bool BatchActive => BatchConcurrency is not null;
}
