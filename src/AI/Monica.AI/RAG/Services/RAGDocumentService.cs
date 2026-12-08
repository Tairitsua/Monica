using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Microsoft.Extensions.Logging;

namespace Monica.AI.RAG.Services;

/// <summary>
/// Owns the RAG indexing queue, reindex transitions, and vector-aware document removal.
/// </summary>
internal sealed class RAGDocumentService(
    IDocumentIndexStateStore indexStateStore,
    IKnowledgeDocumentSourceStore sourceStore,
    RAGIndexStateCoordinator indexStates,
    RAGVectorCollectionCoordinator vectorCollections,
    RAGIndexingActivity indexingActivity,
    ILogger<RAGDocumentService> logger)
{
    /// <summary>Returns the queue after recovering stale indexing states.</summary>
    public async Task<IReadOnlyList<DocumentQueueItem>> GetQueueAsync(
        string knowledgeBaseId,
        CancellationToken ct = default)
    {
        var knowledgeBase = await indexStates.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        _ = await ConvergeInactiveAsync(knowledgeBase.Id, ct);
        return await indexStates.GetDocumentQueueAsync(knowledgeBase.Id, ct);
    }

    /// <summary>Recovers persisted indexing states that have no live process activity.</summary>
    public async Task<int> ConvergeInactiveAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        var recovered = await indexStates.ConvergeInactiveIndexingDocumentsAsync(
            KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId),
            indexingActivity.IsActive,
            ct);
        if (recovered > 0)
        {
            logger.LogInformation(
                "Recovered {RecoveredCount} stale indexing documents in '{KnowledgeBaseId}'.",
                recovered,
                knowledgeBaseId);
        }

        return recovered;
    }

    /// <summary>Returns persisted source content for one queued document.</summary>
    public async Task<string?> GetSourceContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        var knowledgeBase = await indexStates.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        var state = await indexStates.GetDocumentStateAsync(knowledgeBase.Id, documentPath, ct);
        return state is null ? null : await sourceStore.GetContentAsync(knowledgeBase.Id, state.DocumentPath, ct);
    }

    /// <summary>Removes current vectors and returns a document to pending state.</summary>
    public async Task QueueForReindexAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        var knowledgeBase = await indexStates.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        var state = await indexStates.GetDocumentStateRequiredAsync(knowledgeBase.Id, documentPath, ct);
        _ = await vectorCollections.RemoveIndexedDocumentDataAsync(knowledgeBase, state, ct);
        await indexStates.SetPendingStateAsync(state, resetChunkMetadata: true, ct);
        await indexStates.RefreshKnowledgeBaseStatsAsync(knowledgeBase, ct);
    }

    /// <summary>Clears the vector collection and returns all documents to pending state.</summary>
    public async Task<int> QueueKnowledgeBaseForReindexAsync(
        string knowledgeBaseId,
        CancellationToken ct = default)
    {
        var knowledgeBase = await indexStates.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        _ = await ConvergeInactiveAsync(knowledgeBase.Id, ct);
        var states = await indexStateStore.GetDocumentStatesAsync(knowledgeBase.Id, ct);
        EnsureNoActiveIndexing(states, "reindex all documents");
        await vectorCollections.ClearCollectionCacheAndStorageAsync(knowledgeBase.Id, ct);
        await indexStates.ResetKnowledgeBaseDocumentStatesForReindexAsync(knowledgeBase.Id, ct);
        await indexStates.RefreshKnowledgeBaseStatsAsync(knowledgeBase, ct);
        return states.Count;
    }

    /// <summary>Removes only non-indexed queue entries and their source content.</summary>
    public async Task<int> ClearPendingQueueAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        var knowledgeBase = await indexStates.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        _ = await ConvergeInactiveAsync(knowledgeBase.Id, ct);
        var states = await indexStateStore.GetDocumentStatesAsync(knowledgeBase.Id, ct);
        EnsureNoActiveIndexing(states, "clear the queue");
        var queued = states.Where(static state => state.Status != DocumentStatus.Done).ToList();
        foreach (var state in queued)
        {
            await sourceStore.DeleteContentAsync(knowledgeBase.Id, state.DocumentPath, ct);
            await indexStates.DeleteDocumentStateAsync(knowledgeBase.Id, state.DocumentPath, ct);
        }

        await indexStates.RefreshKnowledgeBaseStatsAsync(knowledgeBase, ct);
        return queued.Count;
    }

    private void EnsureNoActiveIndexing(IEnumerable<DocumentIndexState> states, string operation)
    {
        if (states.Any(state =>
                state.Status == DocumentStatus.Indexing
                && indexingActivity.IsActive(state.KnowledgeBaseId, state.DocumentPath)))
        {
            throw new InvalidOperationException($"Cannot {operation} while indexing is in progress.");
        }
    }
}
