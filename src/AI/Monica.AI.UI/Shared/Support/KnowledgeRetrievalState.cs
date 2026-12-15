using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Facades;
using Monica.AI.RAG.Models;
using Monica.Core.Results;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Shares accepted host evidence and batch receipts across the four knowledge workbenches in one circuit.</summary>
internal sealed class KnowledgeRetrievalState(
    RAGIndexingFacade indexing, RAGVectorStoreFacade vectors, EmbeddingModelFacade embeddings,
    ChunkerFacade chunkers, IServiceScopeFactory scopes, ILogger<KnowledgeRetrievalState> logger)
{
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly Dictionary<string, Task<Result>> _batches = new(StringComparer.OrdinalIgnoreCase);

    internal KnowledgeRetrievalSnapshot? Snapshot { get; private set; }
    internal string? CaptureError { get; private set; }
    internal VectorStoreConnectionTestResult? VectorProbe { get; private set; }
    internal Dictionary<string, EmbeddingModelConnectionTestResult> ModelProbes { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    internal bool HasActiveBatches => Snapshot?.Collections.Any(c => c.Evidence.BatchActive || c.Indexing > 0) == true
        || _batches.Values.Any(task => !task.IsCompleted);
    internal bool IsBatchActive(KnowledgeCollectionView collection) => collection.Evidence.BatchActive
        || _batches.TryGetValue(collection.Id, out var task) && !task.IsCompleted;
    internal Result? BatchOutcome(string id) =>
        _batches.TryGetValue(id, out var task) && task.IsCompletedSuccessfully ? task.Result : null;

    internal async Task RefreshAsync(bool force, bool sample, CancellationToken ct)
    {
        await _captureGate.WaitAsync(ct);
        try
        {
            if (!force && Snapshot is not null) return;
            var inventory = indexing.GetCollectionReadinessAsync(sample, ct);
            var models = embeddings.GetEmbeddingModelDiagnosticsAsync();
            var routing = chunkers.GetManagementStateAsync();
            var store = await vectors.GetDiagnosticsAsync();
            await Task.WhenAll(inventory, models, routing);
            ct.ThrowIfCancellationRequested();

            var inventoryResult = await inventory;
            var modelsResult = await models;
            var routingResult = await routing;
            if (inventoryResult.IsFailure() || inventoryResult.Data is not { } collections
                || modelsResult.IsFailure() || modelsResult.Data is not { } providerModels)
            {
                CaptureError = inventoryResult.IsFailure() ? inventoryResult.Message : modelsResult.Message;
                return;
            }

            var previous = Snapshot;
            var descriptors = providerModels.ToDictionary(model => model.ModelKey, StringComparer.OrdinalIgnoreCase);
            var readings = collections.Select(collection =>
            {
                if (!sample && previous?.Find(collection.Collection.Id) is { } prior
                    && prior.BindingKey == KnowledgeCollectionView.GetBindingKey(collection.Collection)
                    && prior.Documents.Where(d => d.Status == DocumentStatus.Done)
                        .Select(d => (d.Id, d.ChunkCount, d.IndexedAt)).SequenceEqual(collection.Documents
                            .Where(d => d.Status == DocumentStatus.Done).Select(d => (d.Id, d.ChunkCount, d.IndexedAt))))
                {
                    collection = collection with
                    {
                        Validation = prior.Evidence.Validation, ValidationError = prior.Evidence.ValidationError,
                        VectorStoreUnavailable = prior.Evidence.VectorStoreUnavailable
                    };
                }
                return new KnowledgeCollectionView(collection, descriptors);
            }).OrderBy(collection => collection.TriageOrder).ThenBy(collection => collection.Collection.Name, StringComparer.OrdinalIgnoreCase).ToArray();

            Snapshot = new KnowledgeRetrievalSnapshot(DateTimeOffset.UtcNow, readings, providerModels,
                store.Data, store.IsFailure() ? store.Message : null,
                routingResult.Data ?? previous?.Chunking, routingResult.IsFailure() ? routingResult.Message : null);
            CaptureError = null;
        }
        finally { _captureGate.Release(); }
    }

    internal void SubmitBatch(string id, string[] documentIds, int concurrency)
    {
        if (Snapshot?.Find(id)?.Evidence.BatchActive == true || (_batches.TryGetValue(id, out var task) && !task.IsCompleted)) return;
        _batches[id] = RunBatchAsync(id, documentIds, concurrency);
    }

    private async Task<Result> RunBatchAsync(string id, string[] documentIds, int concurrency)
    {
        try
        {
            // A new service scope gives admitted indexing a process lifetime independent of navigation and circuit disposal.
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<RAGIndexingFacade>()
                .StartBatchAsync(id, documentIds, concurrency);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Indexing submission failed for '{CollectionId}'.", id);
            return Result.Failure(ex.Message);
        }
    }

    internal async Task ProbeVectorAsync(CancellationToken ct)
    {
        var result = await vectors.TestConnectionAsync(ct);
        ct.ThrowIfCancellationRequested();
        VectorProbe = result.Data ?? new VectorStoreConnectionTestResult
        {
            Succeeded = false, ProbeCollectionName = string.Empty, Message = result.Message ?? string.Empty
        };
    }
}

internal sealed record KnowledgeRetrievalSnapshot(
    DateTimeOffset CapturedAt, IReadOnlyList<KnowledgeCollectionView> Collections,
    IReadOnlyList<EmbeddingModelDiagnosticInfo> Models, VectorStoreDiagnosticInfo? Store,
    string? StoreError, ChunkerManagementState? Chunking, string? ChunkingError)
{
    internal KnowledgeCollectionView? Find(string? id) =>
        Collections.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    internal IEnumerable<ChunkerExtensionInventory> Unrouted => Chunking is null
        ? [] : Chunking.Extensions.Where(e => !Chunking.Routes.Any(r => r.Extension == e.Extension));
}

/// <summary>A collection reading projected for the Knowledge and Retrieval components.</summary>
public sealed class KnowledgeCollectionView
{
    internal KnowledgeCollectionView(RAGCollectionReadiness evidence,
        IReadOnlyDictionary<string, EmbeddingModelDiagnosticInfo> models)
    {
        Evidence = evidence;
        BindingKey = GetBindingKey(evidence.Collection);
        Model = models.GetValueOrDefault(BindingKey);
        foreach (var doc in Documents)
        {
            if (doc.Status == DocumentStatus.Done) Done++;
            else if (doc.Status == DocumentStatus.Indexing) Indexing++;
            else if (doc.Status == DocumentStatus.Pending) Pending++;
            else if (doc.Status == DocumentStatus.Error) Errors++;
            Chunks += doc.ChunkCount;
        }
    }

    internal RAGCollectionReadiness Evidence { get; }
    internal Monica.AI.KnowledgeBase.Models.KnowledgeBase Collection => Evidence.Collection;
    internal string Id => Collection.Id;
    internal IReadOnlyList<DocumentQueueItem> Documents => Evidence.Documents;
    internal string BindingKey { get; }
    internal EmbeddingModelDiagnosticInfo? Model { get; }
    internal bool IsBound => BindingKey.Length > 0;
    internal bool IsProviderValid => Model?.IsProviderValid == true;
    internal int Done { get; }
    internal int Indexing { get; }
    internal int Pending { get; }
    internal int Errors { get; }
    internal int Chunks { get; }
    internal int NeedWork => Pending + Indexing + Errors;

    internal string VectorState => !IsBound ? "NoIndex"
        : Evidence.VectorStoreUnavailable ? "StoreError"
        : !IsProviderValid ? "Unavailable"
        : Done == 0 ? "NoIndex"
        : Evidence.Validation is not { WasValidated: true } ? "Unavailable"
        : Evidence.Validation.HasValidVectors ? "Present" : "Missing";

    internal int TriageOrder => VectorState == "Missing" ? 0 : Errors > 0 ? 1 : IsBound && !IsProviderValid ? 2
        : Standing == "attention" ? 3 : Standing == "indexing" ? 4 : IsBound ? 5 : 6;

    internal string Standing => !IsBound ? "lookup"
        : !IsProviderValid || (Done > 0 && VectorState is "Missing" or "StoreError" or "Unavailable")
            || Errors > 0 || (Pending > 0 && Indexing == 0) ? "attention"
        : Indexing > 0 ? "indexing" : "ready";

    internal static string GetBindingKey(Monica.AI.KnowledgeBase.Models.KnowledgeBase collection) =>
        string.IsNullOrWhiteSpace(collection.EmbeddingProviderId) || string.IsNullOrWhiteSpace(collection.EmbeddingModelName)
            ? "" : EmbeddingModelOption.ToModelKey(collection.EmbeddingProviderId, collection.EmbeddingModelName);
}
