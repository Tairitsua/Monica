using Monica.AI.KnowledgeBase.Models;
using DocumentIndexStateModel = Monica.AI.KnowledgeBase.Models.DocumentIndexState;
using KnowledgeBaseModel = Monica.AI.KnowledgeBase.Models.KnowledgeBase;

namespace Monica.AI.KnowledgeBase.Abstractions;

/// <summary>
/// Unified store for knowledge-base metadata and document index states.
/// </summary>
/// <remarks>
/// Document lookups resolve case-insensitive aliases and return the stored canonical identity. Writes must use
/// validated canonical keys, including the stored spelling when updating an existing row.
/// </remarks>
public interface IDocumentIndexStateStore
{
    Task<IReadOnlyList<KnowledgeBaseModel>> GetKnowledgeBasesAsync(CancellationToken ct = default);

    Task<KnowledgeBaseModel?> GetKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default);

    Task UpsertKnowledgeBaseAsync(KnowledgeBaseModel knowledgeBase, CancellationToken ct = default);

    Task DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default);

    Task<IReadOnlyList<DocumentIndexStateModel>> GetDocumentStatesAsync(
        string knowledgeBaseId,
        CancellationToken ct = default);

    Task<IReadOnlyList<DocumentIndexStateModel>> GetAllDocumentStatesAsync(CancellationToken ct = default);

    Task<DocumentIndexStateModel?> GetDocumentStateAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default);

    /// <summary>
    /// Adds pending states for the given canonical knowledge base atomically, skipping existing document IDs
    /// using the same case-insensitive comparison as document lookups. Each supplied state must belong to this base.
    /// Failure or cancellation must not publish partial changes. Once committed, return the result rather than throwing cancellation.
    /// </summary>
    Task<KnowledgeBaseDocumentImportResult> AddPendingDocumentStatesAsync(
        string knowledgeBaseId,
        IEnumerable<DocumentIndexStateModel> states,
        CancellationToken ct = default);

    Task UpsertDocumentStateAsync(DocumentIndexStateModel state, CancellationToken ct = default);

    /// <summary>Updates a document state only if its row still exists; never recreates a deleted row.</summary>
    Task UpdateDocumentStateIfExistsAsync(DocumentIndexStateModel state, CancellationToken ct = default);

    Task DeleteDocumentStateAsync(string knowledgeBaseId, string documentPath, CancellationToken ct = default);

    Task DeleteKnowledgeBaseDocumentStatesAsync(string knowledgeBaseId, CancellationToken ct = default);
}
