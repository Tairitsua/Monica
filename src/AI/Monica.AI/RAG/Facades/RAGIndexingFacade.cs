using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.AI.RAG.Models;
using Monica.AI.RAG.Services;
using Monica.AI.RAG.Services.Support;
using Monica.Core.Results;

namespace Monica.AI.RAG.Facades;

/// <summary>Host-facing document queue, indexing operation, and chunk-view entry point.</summary>
public sealed class RAGIndexingFacade
{
    private readonly RAGDocumentService documentService;
    private readonly RAGReadinessService readiness;
    private readonly BatchIndexCoordinator batchCoordinator;
    private readonly ChunkViewCoordinator chunkViewCoordinator;
    private readonly ILogger<RAGIndexingFacade> logger;

    private readonly IPermissionAuthorizer authorizer;

    internal RAGIndexingFacade(
        IPermissionAuthorizer authorizer,
        RAGDocumentService documentService,
        RAGReadinessService readiness,
        BatchIndexCoordinator batchCoordinator,
        ChunkViewCoordinator chunkViewCoordinator,
        ILogger<RAGIndexingFacade> logger)
    {
        this.authorizer = authorizer;
        this.documentService = documentService;
        this.readiness = readiness;
        this.batchCoordinator = batchCoordinator;
        this.chunkViewCoordinator = chunkViewCoordinator;
        this.logger = logger;
    }

    /// <summary>Captures host-wide knowledge-base inventories and active batch status.</summary>
    /// <param name="validateVectors">Also check the first and last vectors of indexed documents. Provider failures
    /// are retained per collection and do not discard an otherwise available inventory.</param>
    /// <param name="ct">Cancels the inventory capture and any in-flight validation.</param>
    /// <returns>A failed result when the document inventory could not be captured.</returns>
    public async Task<Result<IReadOnlyList<RAGCollectionReadiness>>> GetCollectionReadinessAsync(
        bool validateVectors = true, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<RAGCollectionReadiness>>();

        try { return Result.Success(await readiness.CaptureAsync(validateVectors, ct)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to capture RAG collection readiness.");
            return Result.Failure<IReadOnlyList<RAGCollectionReadiness>>("RAGIndexing operation failed.");
        }
    }

    /// <summary>Clears pending and failed queue entries.</summary>
    public async Task<Result<int>> ClearPendingQueueAsync(string knowledgeBaseId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure<int>();
        return await ExecuteAsync(
            () => documentService.ClearPendingQueueAsync(knowledgeBaseId),
            $"clear pending queue for '{knowledgeBaseId}'");
    }

    /// <summary>Returns one document to pending state after removing current vectors.</summary>
    public async Task<Result> QueueDocumentForReindexAsync(string knowledgeBaseId, string documentId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            await documentService.QueueForReindexAsync(knowledgeBaseId, documentId);
            return Result.Success().WithMessage("Document queued for reindexing.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to queue '{DocumentId}' for reindexing.", documentId);
            return Result.Failure("Failed to queue document.");
        }
    }

    /// <summary>Returns every document in a knowledge base to pending state.</summary>
    public async Task<Result<int>> QueueKnowledgeBaseForReindexAsync(string knowledgeBaseId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure<int>();
        return await ExecuteAsync(
            () => documentService.QueueKnowledgeBaseForReindexAsync(knowledgeBaseId),
            $"queue '{knowledgeBaseId}' for reindexing");
    }

    /// <summary>Indexes one queued document.</summary>
    public async Task<Result> IndexDocumentAsync(
        string knowledgeBaseId,
        string documentId,
        IProgress<IndexingProgress>? progress = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            ct.ThrowIfCancellationRequested();
            await batchCoordinator.StartDocumentIndexingAsync(knowledgeBaseId, documentId, progress, ct);
            return Result.Success().WithMessage("Document indexed successfully.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index '{DocumentId}'.", documentId);
            return Result.Failure("Failed to index document.");
        }
    }

    /// <summary>Starts a tracked batch indexing operation.</summary>
    public async Task<Result> StartBatchAsync(
        string knowledgeBaseId,
        IEnumerable<string>? documentIds = null,
        int maxConcurrency = 5,
        IProgress<IndexingProgress>? progress = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        var outcome = await batchCoordinator.StartBatchIndexingAsync(
            knowledgeBaseId,
            maxConcurrency,
            progress,
            ct,
            documentIds);
        if (outcome.Succeeded) return Result.Success().WithMessage(outcome.Message);
        // Batch failures may include raw provider exceptions and per-document evidence.
        return Result.Failure(outcome.Cancelled ? "Request was cancelled." : "Batch indexing completed with errors.");
    }

    /// <summary>Requests cancellation of an active batch operation.</summary>
    public async Task<Result> CancelBatchAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            return Result.Success().WithMessage(await batchCoordinator.CancelBatchIndexingAsync(knowledgeBaseId, ct));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to cancel batch indexing for '{KnowledgeBaseId}'.", knowledgeBaseId);
            return Result.Failure("Failed to cancel indexing.");
        }
    }

    /// <summary>Returns whether a batch operation is active.</summary>
    public async Task<Result<bool>> IsBatchActiveAsync(string knowledgeBaseId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<bool>();

        return Result.Success(batchCoordinator.IsBatchIndexingActive(knowledgeBaseId));
    }

    /// <summary>Returns original source text and chunk highlights.</summary>
    public async Task<Result<DocumentChunkView>> GetDocumentChunksAsync(
        string knowledgeBaseId,
        string documentId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<DocumentChunkView>();
        return await ExecuteAsync(
            () => chunkViewCoordinator.GetDocumentChunksAsync(knowledgeBaseId, documentId),
            $"load chunks for '{documentId}'");
    }

    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action, string operation)
    {
        try
        {
            return Result.Success(await action());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to {Operation}.", operation);
            return Result.Failure<T>($"Failed to {operation}.");
        }
    }
}
