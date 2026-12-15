using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.AI.RAG.Models;
using Monica.AI.RAG.Services;
using Monica.Core.Results;

namespace Monica.AI.RAG.Facades;

/// <summary>
/// Host-facing facade for chunker management and chunking test operations.
/// </summary>
public sealed class ChunkerFacade
{
    private readonly RAGChunkingService chunkingService;
    private readonly ILogger<ChunkerFacade> logger;

    private readonly IPermissionAuthorizer authorizer;

    internal ChunkerFacade(
        IPermissionAuthorizer authorizer,
        RAGChunkingService chunkingService,
        ILogger<ChunkerFacade> logger)
    {
        this.authorizer = authorizer;
        this.chunkingService = chunkingService;
        this.logger = logger;
    }

    public async Task<Result<ChunkerManagementState>> GetManagementStateAsync()
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<ChunkerManagementState>();

        try
        {
            var state = await chunkingService.GetManagementStateAsync();
            return Result.Success(state);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load chunker management state.");
            return Result.Failure<ChunkerManagementState>("Failed to load chunker configuration.");
        }
    }

    public async Task<Result<ChunkerRoutingChangePreview>> PreviewRoutingChangeAsync(
        string extension,
        string targetChunkerId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<ChunkerRoutingChangePreview>();

        try
        {
            var preview = await chunkingService.PreviewRoutingChangeAsync(extension, targetChunkerId);
            return Result.Success(preview);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to preview chunker routing change for extension '{Extension}' to '{ChunkerId}'.",
                extension,
                targetChunkerId);
            return Result.Failure<ChunkerRoutingChangePreview>("Failed to preview routing change.");
        }
    }

    public async Task<Result<ChunkerRoutingApplyResult>> ApplyRoutingChangeAsync(
        string extension,
        string targetChunkerId)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure<ChunkerRoutingApplyResult>();

        try
        {
            var result = await chunkingService.ApplyRoutingChangeAsync(extension, targetChunkerId);
            return Result.Success(result);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to apply chunker routing change for extension '{Extension}' to '{ChunkerId}'.",
                extension,
                targetChunkerId);
            return Result.Failure<ChunkerRoutingApplyResult>("Failed to apply routing change.");
        }
    }

    public async Task<Result<ChunkerTestResult>> TestChunkerAsync(
        string chunkerId,
        string documentName,
        string content)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<ChunkerTestResult>();

        try
        {
            var result = await chunkingService.TestAsync(chunkerId, documentName, content);
            return Result.Success(result);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to test chunker '{ChunkerId}'.", chunkerId);
            return Result.Failure<ChunkerTestResult>("Failed to test chunker.");
        }
    }
}
