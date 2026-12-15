using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.AI.RAG.Models;
using Monica.AI.RAG.Services;
using Monica.Core.Results;

namespace Monica.AI.RAG.Facades;

/// <summary>Host-facing semantic retrieval entry point.</summary>
public sealed class RAGSearchFacade
{
    private readonly RAGSearchService service;
    private readonly ILogger<RAGSearchFacade> logger;

    private readonly IPermissionAuthorizer authorizer;

    internal RAGSearchFacade(
        IPermissionAuthorizer authorizer,
        RAGSearchService service, ILogger<RAGSearchFacade> logger)
    {
        this.authorizer = authorizer;
        this.service = service;
        this.logger = logger;
    }

    /// <summary>Searches selected knowledge bases.</summary>
    public async Task<Result<IReadOnlyList<TextSearchResult>>> SearchAsync(
        string query,
        IEnumerable<string> knowledgeBaseIds,
        int topK = 5,
        RAGSearchEmbeddingOverride? embeddingOverride = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<TextSearchResult>>();

        try
        {
            return Result.Success(await service.SearchAsync(query, knowledgeBaseIds, topK, embeddingOverride, ct));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Semantic search failed for '{Query}'.", query);
            return Result.Failure<IReadOnlyList<TextSearchResult>>("Search failed.");
        }
    }
}
