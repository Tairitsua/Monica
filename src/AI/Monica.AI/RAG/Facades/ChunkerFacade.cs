using Monica.AI.Configuration.Services;
using Monica.Core.Configuration;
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
    private readonly IOptionsEditor<ChunkerRoutingConfiguration>? editor;

    private readonly IPermissionAuthorizer authorizer;

    internal ChunkerFacade(
        IPermissionAuthorizer authorizer,
        RAGChunkingService chunkingService,
        ILogger<ChunkerFacade> logger,
        IOptionsEditor<ChunkerRoutingConfiguration>? editor)
    {
        this.authorizer = authorizer;
        this.chunkingService = chunkingService;
        this.logger = logger;
        this.editor = editor;
    }

    public async Task<Result<ChunkerManagementState>> GetManagementStateAsync()
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<ChunkerManagementState>();

        try
        {
            var state = await chunkingService.GetManagementStateAsync();
            state.CanEdit = editor is not null && (await authorizer.AuthorizeAsync(RAGPermissions.Manage)).IsAllowed
                && await editor.ReadForEditingAsync(CancellationToken.None) is not null;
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
            var draft = await editor.ReadForEditingAsync(CancellationToken.None);
            var preview = await chunkingService.PreviewRoutingChangeAsync(extension, targetChunkerId, draft);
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

    /// <summary>Applies the exact preview that was reviewed. Reload on conflict.</summary>
    public async Task<Result<ChunkerRoutingApplyResult>> ApplyRoutingChangeAsync(
        ChunkerRoutingChangePreview preview, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(RAGPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ChunkerRoutingApplyResult>();

        try
        {
            if (editor is null) throw new AISettingsEditException(OptionsWriteStatus.Forbidden);
            return Result.Success(await chunkingService.ApplyRoutingChangeAsync(preview, editor, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (AISettingsEditException ex) { return Result.Failure<ChunkerRoutingApplyResult>(ex.Message, ex.ResultStatus); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to apply routing change for extension '{Extension}'.", preview.Extension);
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
