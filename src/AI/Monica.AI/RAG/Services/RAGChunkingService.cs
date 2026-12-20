using Microsoft.Extensions.Logging;
using Monica.AI.Configuration.Services;
using Monica.Core.Configuration;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Abstractions;
using Monica.AI.RAG.Models;
using KnowledgeBaseModel = Monica.AI.KnowledgeBase.Models.KnowledgeBase;

namespace Monica.AI.RAG.Services;

/// <summary>
/// Owns chunk previews, chunker diagnostics, and persisted extension routing changes.
/// </summary>
internal sealed class RAGChunkingService(
    IDocumentIndexStateStore indexStateStore,
    IKnowledgeDocumentSourceStore sourceStore,
    RAGIndexStateCoordinator indexStateCoordinator,
    RAGVectorCollectionCoordinator vectorCollections,
    ChunkerRegistry chunkerRegistry,
    ILogger<RAGChunkingService> logger)
{
    /// <summary>Builds a chunk view from persisted source content.</summary>
    public async Task<DocumentChunkView?> GetDocumentChunkViewAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        var knowledgeBase = await indexStateCoordinator.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        var state = await indexStateCoordinator.GetDocumentStateAsync(knowledgeBase.Id, documentPath, ct);
        if (state is null)
        {
            return null;
        }

        var content = await sourceStore.GetContentAsync(knowledgeBase.Id, state.DocumentPath, ct);
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var chunker = await ResolveChunkerForViewAsync(state, ct);
        return BuildChunkView(
            content,
            chunker.ChunkDocument(content, state.DocumentPath, state.DocumentName),
            chunker.ChunkerId,
            isPreview: false,
            state.DocumentPath,
            state.DocumentName,
            state.SourceKind,
            state.SourceGroupKey);
    }

    /// <summary>Builds a non-persisted chunk preview.</summary>
    public async Task<DocumentChunkView> BuildPreviewAsync(
        string knowledgeBaseId,
        string documentPath,
        string documentTitle,
        string content,
        string? sourceKind = null,
        string? sourceGroupKey = null,
        CancellationToken ct = default)
    {
        _ = await indexStateCoordinator.GetKnowledgeBaseRequiredAsync(knowledgeBaseId, ct);
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("Cannot build chunk preview from empty content.");
        }

        var chunker = await chunkerRegistry.ResolveChunkerAsync(documentPath, ct);
        return BuildChunkView(
            content,
            chunker.ChunkDocument(content, documentPath, documentTitle),
            chunker.ChunkerId,
            isPreview: true,
            documentPath,
            documentTitle,
            sourceKind,
            sourceGroupKey);
    }

    /// <summary>Returns chunker registrations and routing state.</summary>
    public async Task<ChunkerManagementState> GetManagementStateAsync(CancellationToken ct = default)
    {
        var registrations = chunkerRegistry.GetManagementState();
        var documents = await indexStateStore.GetAllDocumentStatesAsync(ct);
        var extensions = documents
            .GroupBy(static state => KnowledgeDocumentPathPolicy.GetExtension(state.DocumentPath).ToLowerInvariant())
            .OrderBy(static group => group.Key, StringComparer.Ordinal)
            .Select(static group => new ChunkerExtensionInventory(group.Key, group.Count(),
                group.Count(static state => state.Status == DocumentStatus.Done), group
                    .Select(static state => state.KnowledgeBaseId).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToArray();
        return new ChunkerManagementState
        {
            Chunkers = registrations.Chunkers,
            Routes = registrations.Routes,
            Extensions = extensions
        };
    }

    /// <summary>Previews the documents affected by a routing change.</summary>
    public async Task<ChunkerRoutingChangePreview> PreviewRoutingChangeAsync(
        string extension,
        string targetChunkerId,
        OptionsDocument<ChunkerRoutingConfiguration>? draft,
        CancellationToken ct = default)
    {
        var normalizedExtension = NormalizeExtension(extension);
        var route = chunkerRegistry.GetRoutes(draft?.Value).FirstOrDefault(candidate =>
                        string.Equals(candidate.Extension, normalizedExtension, StringComparison.OrdinalIgnoreCase))
                    ?? throw new NotSupportedException(
                        $"No chunker route is available for extension '{normalizedExtension}'.");
        if (!route.CandidateChunkerIds.Contains(targetChunkerId, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Chunker '{targetChunkerId}' does not support extension '{normalizedExtension}'.");
        }

        var affected = await GetAffectedDocumentsAsync(normalizedExtension, ct);
        return new ChunkerRoutingChangePreview
        {
            Extension = normalizedExtension,
            EditRevision = draft?.Revision,
            CurrentChunkerId = route.DefaultChunkerId,
            TargetChunkerId = targetChunkerId,
            AffectedDocumentCount = affected.Count,
            AffectedKnowledgeBaseIds = affected
                .Select(static item => item.KnowledgeBase.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    /// <summary>Commits the reviewed route before touching indexed documents.</summary>
    public async Task<ChunkerRoutingApplyResult> ApplyRoutingChangeAsync(
        ChunkerRoutingChangePreview preview, IOptionsEditor<ChunkerRoutingConfiguration> editor,
        CancellationToken ct)
    {
        if (preview.EditRevision is null) throw new AISettingsEditException(OptionsWriteStatus.Forbidden);
        var extension = NormalizeExtension(preview.Extension);
        var affected = await GetAffectedDocumentsAsync(extension, ct);
        if (affected.Count != preview.AffectedDocumentCount ||
            !affected.Select(item => item.KnowledgeBase.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(preview.AffectedKnowledgeBaseIds))
            throw new AISettingsEditException(OptionsWriteStatus.Conflict);

        var saved = await editor.CommitAsync(preview.EditRevision, edit =>
        {
            var route = chunkerRegistry.GetRoutes(edit.Value).Single(row => row.Extension == extension);
            if (!string.Equals(route.DefaultChunkerId, preview.CurrentChunkerId, StringComparison.OrdinalIgnoreCase))
                throw new AISettingsEditException(OptionsWriteStatus.Conflict);
            var target = route.CandidateChunkerIds.Single(id =>
                string.Equals(id, preview.TargetChunkerId, StringComparison.OrdinalIgnoreCase));
            if (target == route.DefaultChunkerId) return;
            edit.Set(x => x.DefaultChunkers, new Dictionary<string, string>(edit.Value.DefaultChunkers,
                StringComparer.OrdinalIgnoreCase) { [extension] = target });
        }, $"Change default chunker for {extension}", ct);

        var marked = 0;
        var review = saved.RequiresReview();
        if (saved.Status == OptionsWriteStatus.Applied)
        {
            // The setting is durable. A partial cleanup must be reported separately from a rejected save.
            try
            {
                foreach (var item in affected)
                {
                    _ = await vectorCollections.RemoveIndexedDocumentDataAsync(item.KnowledgeBase, item.State, CancellationToken.None);
                    await indexStateCoordinator.SetPendingStateAsync(item.State, resetChunkMetadata: true, CancellationToken.None);
                    marked++;
                }
                foreach (var knowledgeBase in affected.Select(item => item.KnowledgeBase)
                             .DistinctBy(kb => kb.Id, StringComparer.OrdinalIgnoreCase))
                    await indexStateCoordinator.RefreshKnowledgeBaseStatsAsync(knowledgeBase, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Saved route for {Extension}, but cleanup stopped after marking {Count} documents pending.",
                    extension, marked);
                review = true;
            }
        }

        return new ChunkerRoutingApplyResult
        {
            Extension = extension,
            TargetChunkerId = preview.TargetChunkerId,
            MarkedPendingDocumentCount = marked,
            RequiresReview = review
        };
    }

    /// <summary>Runs one chunker against supplied text without persisting changes.</summary>
    public Task<ChunkerTestResult> TestAsync(
        string chunkerId,
        string documentName,
        string content,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkerId);
        if (!chunkerRegistry.TryGetChunker(chunkerId, out var chunker) || chunker is null)
        {
            throw new KeyNotFoundException($"Chunker '{chunkerId}' was not found.");
        }

        var resolvedName = string.IsNullOrWhiteSpace(documentName) ? "sample.md" : documentName.Trim();
        var originalText = content ?? string.Empty;
        var chunks = chunker.ChunkDocument(originalText, resolvedName, Path.GetFileNameWithoutExtension(resolvedName));
        return Task.FromResult(new ChunkerTestResult
        {
            ChunkerId = chunker.ChunkerId,
            DocumentName = resolvedName,
            OriginalText = originalText,
            Chunks = BuildHighlights(originalText, chunks)
        });
    }

    private async Task<List<AffectedDocument>> GetAffectedDocumentsAsync(string extension, CancellationToken ct)
    {
        var states = await indexStateStore.GetAllDocumentStatesAsync(ct);
        var knowledgeBases = (await indexStateStore.GetKnowledgeBasesAsync(ct))
            .ToDictionary(static item => item.Id, StringComparer.OrdinalIgnoreCase);

        return states
            .Where(state => state.Status == DocumentStatus.Done
                            && string.Equals(
                                NormalizeExtension(KnowledgeDocumentPathPolicy.GetExtension(state.DocumentPath)),
                                extension,
                                StringComparison.OrdinalIgnoreCase))
            .GroupBy(
                static state => $"{state.KnowledgeBaseId}::{state.DocumentPath}",
                StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.OrderByDescending(static state => state.UpdatedAt).First())
            .Where(state => knowledgeBases.ContainsKey(state.KnowledgeBaseId))
            .Select(state => new AffectedDocument(knowledgeBases[state.KnowledgeBaseId], state))
            .ToList();
    }

    private async Task<IDocumentChunker> ResolveChunkerForViewAsync(DocumentIndexState state, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(state.ChunkerId)
            && chunkerRegistry.TryGetChunker(state.ChunkerId, out var fixedChunker)
            && fixedChunker is not null)
        {
            return fixedChunker;
        }

        return await chunkerRegistry.ResolveChunkerAsync(state.DocumentPath, ct);
    }

    private static DocumentChunkView BuildChunkView(
        string originalText,
        IReadOnlyList<DocumentChunk> chunks,
        string chunkerId,
        bool isPreview,
        string documentPath,
        string documentName,
        string? sourceKind,
        string? sourceGroupKey)
        => new()
        {
            DocumentPath = documentPath,
            DocumentName = documentName,
            OriginalText = originalText,
            Chunks = BuildHighlights(originalText, chunks),
            ChunkerId = chunkerId,
            IsPreview = isPreview,
            SourceKind = RAGIndexStateCoordinator.NormalizeSourceKind(sourceKind),
            SourceGroupKey = sourceGroupKey
        };

    private static IReadOnlyList<ChunkHighlight> BuildHighlights(
        string originalText,
        IReadOnlyList<DocumentChunk> chunks)
        => chunks
            .OrderBy(static chunk => chunk.ChunkIndex)
            .Select(chunk =>
            {
                var start = Math.Clamp(chunk.StartOffset, 0, originalText.Length);
                return new ChunkHighlight
                {
                    Index = chunk.ChunkIndex,
                    Start = start,
                    End = Math.Clamp(chunk.EndOffset, start, originalText.Length),
                    Section = chunk.SectionPath,
                    IsMatched = false
                };
            })
            .ToList();

    private static string NormalizeExtension(string extension)
    {
        var normalized = extension.Trim().ToLowerInvariant();
        return normalized.Length == 0 || normalized.StartsWith(".", StringComparison.Ordinal)
            ? normalized
            : $".{normalized}";
    }

    private sealed record AffectedDocument(KnowledgeBaseModel KnowledgeBase, DocumentIndexState State);
}
