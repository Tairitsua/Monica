using Microsoft.Extensions.Logging;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.RAG.Models;
using Monica.AI.RAG.Services.Support;
using Monica.Core.Extensions;

namespace Monica.AI.RAG.Services;

/// <summary>Captures current inventory and representative vector evidence across collections with bounded I/O.</summary>
internal sealed class RAGReadinessService(
    IKnowledgeBaseStore store,
    RAGVectorStoreService vectors,
    RAGDocumentService documents,
    RAGBatchIndexOperationRegistry batches,
    ILogger<RAGReadinessService> logger)
{
    private const int MAX_CONCURRENT_COLLECTIONS = 4;

    public async Task<IReadOnlyList<RAGCollectionReadiness>> CaptureAsync(
        bool validateVectors, CancellationToken ct)
    {
        var collections = await store.GetKnowledgeBasesAsync(ct);
        var readings = new RAGCollectionReadiness[collections.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, collections.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MAX_CONCURRENT_COLLECTIONS, CancellationToken = ct },
            async (index, token) =>
            {
                var collection = collections[index];
                var isBound = !string.IsNullOrWhiteSpace(collection.EmbeddingProviderId)
                              && !string.IsNullOrWhiteSpace(collection.EmbeddingModelName);
                KnowledgeBaseVectorValidationResult? validation = null;
                string? validationError = null;
                var storeUnavailable = false;
                if (isBound)
                {
                    if (validateVectors)
                    {
                        try { validation = await vectors.ValidateAsync(collection.Id, token); }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            logger.LogWarning(error, "Could not validate vectors for '{KnowledgeBaseId}'.", collection.Id);
                            validationError = error.GetMessageRecursively();
                            storeUnavailable = RAGFailureTranslator.IsVectorStoreFailure(error);
                        }
                    }
                    else
                    {
                        await documents.ConvergeInactiveAsync(collection.Id, token);
                    }
                }

                var inventory = await store.GetDocumentInventoryAsync(collection.Id, token);
                readings[index] = new RAGCollectionReadiness(collection, inventory, validation, validationError,
                    storeUnavailable, batches.TryGet(collection.Id, out var batch) ? batch?.MaxConcurrency : null);
            });

        return readings.OrderBy(reading => reading.Collection.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(reading => reading.Collection.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
