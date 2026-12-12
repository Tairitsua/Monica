using Monica.AI.KnowledgeBase.Models;
using Monica.AI.KnowledgeBase.Services;
using Monica.AI.RAG.Models;

namespace Monica.AI.RAG.Services.Support;

/// <summary>
/// Coordinates chunk views from persisted source or the document's recorded Markdown group.
/// </summary>
internal sealed class ChunkViewCoordinator(
    RAGChunkingService chunkingService,
    RAGIndexStateCoordinator indexStates,
    KnowledgeDocumentService sources)
{
    public async Task<DocumentChunkView> GetDocumentChunksAsync(
        string kbId,
        string documentId,
        CancellationToken ct = default)
    {
        var indexedView = await chunkingService.GetDocumentChunkViewAsync(kbId, documentId, ct);
        if (indexedView is not null)
        {
            return indexedView;
        }

        var knowledgeBase = await indexStates.GetKnowledgeBaseRequiredAsync(kbId, ct);
        var state = await indexStates.GetDocumentStateRequiredAsync(knowledgeBase.Id, documentId, ct);
        // Only recorded Markdown inventory may fall back to the catalog. Uploaded and unknown sources
        // must never inherit same-path content or provenance from another document.
        var source = string.Equals(state.SourceKind, KnowledgeDocumentSourceKinds.Markdown, StringComparison.OrdinalIgnoreCase)
            ? await sources.ReadMarkdownAsync(state.SourceGroupKey, state.DocumentPath, ct)
            : null;
        if (source is not { } markdown)
        {
            throw new FileNotFoundException(
                $"Document '{documentId}' has no available source content for chunk preview.");
        }

        return await chunkingService.BuildPreviewAsync(
            knowledgeBase.Id,
            state.DocumentPath,
            markdown.Title,
            markdown.Content,
            sourceKind: state.SourceKind,
            sourceGroupKey: state.SourceGroupKey,
            ct: ct);
    }
}
