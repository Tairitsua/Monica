using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.Markdown.Abstractions;

namespace Monica.AI.KnowledgeBase.Services;

/// <summary>
/// Owns knowledge-base document import, inventory, source-content, and removal operations.
/// </summary>
internal sealed class KnowledgeDocumentService(
    IKnowledgeBaseStore store,
    IKnowledgeDocumentSourceStore sourceStore,
    IMarkdownDocumentCatalog markdownCatalog,
    IEnumerable<IKnowledgeBaseLifecycleHandler> lifecycleHandlers)
{
    /// <summary>
    /// Returns the document inventory for a knowledge base.
    /// </summary>
    public async Task<IReadOnlyList<DocumentQueueItem>> GetInventoryAsync(
        string knowledgeBaseId,
        CancellationToken ct = default)
    {
        var knowledgeBase = await GetKnowledgeBaseRequiredAsync(KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId), ct);
        return await store.GetDocumentInventoryAsync(knowledgeBase.Id, ct);
    }

    /// <summary>
    /// Imports markdown documents as pending inventory records.
    /// </summary>
    public async Task<KnowledgeBaseDocumentImportResult> ImportMarkdownAsync(
        string knowledgeBaseId,
        string sourceGroupKey,
        IEnumerable<string> documentIds,
        CancellationToken ct = default)
    {
        var canonicalKbId = KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId);
        var normalizedGroupKey = NormalizeRequiredText(sourceGroupKey, nameof(sourceGroupKey));
        var selectedIds = documentIds
            .Select(static id => KnowledgeDocumentPathPolicy.NormalizeRelativePath(id, nameof(documentIds)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (selectedIds.Count == 0)
        {
            throw new ArgumentException("At least one document must be selected.", nameof(documentIds));
        }

        var knowledgeBase = await GetKnowledgeBaseRequiredAsync(canonicalKbId, ct);
        var states = new List<DocumentIndexState>();
        foreach (var document in await markdownCatalog.GetDocumentsAsync(normalizedGroupKey))
        {
            var canonicalPath = KnowledgeDocumentPathPolicy.NormalizeRelativePath(document.RelativePath);
            if (selectedIds.Contains(canonicalPath))
            {
                states.Add(CreatePendingDocumentState(knowledgeBase.Id, canonicalPath, document.Title,
                    KnowledgeDocumentSourceKinds.Markdown, normalizedGroupKey));
            }
        }

        var result = await store.AddPendingDocumentsAsync(knowledgeBase.Id, states, ct);
        await RefreshStatisticsAsync(knowledgeBase, ct);
        return result;
    }

    /// <summary>
    /// Saves one uploaded document and adds its pending inventory record.
    /// </summary>
    public async Task UploadAsync(
        string knowledgeBaseId,
        string fileName,
        string content,
        CancellationToken ct = default)
    {
        var canonicalKbId = KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId);
        var canonicalFileName = KnowledgeDocumentPathPolicy.NormalizeUploadedFileName(fileName);
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Uploaded document content cannot be empty.", nameof(content));
        }

        var knowledgeBase = await GetKnowledgeBaseRequiredAsync(canonicalKbId, ct);
        if (await store.GetDocumentAsync(knowledgeBase.Id, canonicalFileName, ct) is not null)
        {
            throw DuplicateDocument(knowledgeBase.Id, canonicalFileName);
        }

        await sourceStore.SaveContentAsync(knowledgeBase.Id, canonicalFileName, content, ct);

        KnowledgeBaseDocumentImportResult result;
        try
        {
            result = await store.AddPendingDocumentsAsync(knowledgeBase.Id,
                [CreatePendingDocumentState(knowledgeBase.Id, canonicalFileName, canonicalFileName,
                    KnowledgeDocumentSourceKinds.Uploaded, sourceGroupKey: null)], ct);
        }
        catch
        {
            // Compensate for the unpublished inventory row without masking its failure or cancellation.
            try { await sourceStore.DeleteContentAsync(knowledgeBase.Id, canonicalFileName, CancellationToken.None); }
            catch { }
            throw;
        }

        if (result.AddedCount == 0)
        {
            throw DuplicateDocument(knowledgeBase.Id, canonicalFileName);
        }

        await RefreshStatisticsAsync(knowledgeBase, ct);
    }

    /// <summary>
    /// Returns source content and metadata for one document.
    /// </summary>
    public async Task<KnowledgeBaseDocumentPreview?> GetPreviewAsync(
        string knowledgeBaseId,
        string documentId,
        CancellationToken ct = default)
    {
        var canonicalKbId = KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId);
        var canonicalPath = KnowledgeDocumentPathPolicy.NormalizeRelativePath(documentId, nameof(documentId));
        var knowledgeBase = await GetKnowledgeBaseRequiredAsync(canonicalKbId, ct);
        var document = await store.GetDocumentAsync(knowledgeBase.Id, canonicalPath, ct);
        if (document is null)
        {
            return null;
        }

        var content = await GetContentAsync(knowledgeBase.Id, document, ct);
        return content is null
            ? null
            : new KnowledgeBaseDocumentPreview
            {
                KnowledgeBaseId = knowledgeBase.Id,
                DocumentId = document.Id,
                DocumentName = document.Name,
                Content = content,
                SourceKind = document.SourceKind ?? KnowledgeDocumentSourceKinds.Unknown,
                SourceGroupKey = document.SourceGroupKey
            };
    }

    /// <summary>
    /// Resolves an inventory item's persisted source, or its exact recorded Markdown group and path.
    /// </summary>
    /// <remarks>
    /// Persisted content remains authoritative for every source kind. Without persisted content, only
    /// Markdown records with an explicit group may use the catalog; uploaded and unknown records never
    /// borrow catalog content. Missing groups or paths do not fall back to an unrelated catalog owner.
    /// </remarks>
    public async Task<string?> GetContentAsync(
        string knowledgeBaseId,
        DocumentQueueItem document,
        CancellationToken ct = default)
    {
        var storedContent = await sourceStore.GetContentAsync(knowledgeBaseId, document.Id, ct);
        if (storedContent is not null)
        {
            return storedContent;
        }

        if (!string.Equals(document.SourceKind, KnowledgeDocumentSourceKinds.Markdown, StringComparison.OrdinalIgnoreCase))
            return null;

        var source = await ReadMarkdownAsync(document.SourceGroupKey, document.Id, ct);
        return source?.Content;
    }

    /// <summary>Reads only the recorded group. An unavailable group propagates the catalog error.</summary>
    public async Task<(string Title, string Content)?> ReadMarkdownAsync(
        string? groupKey, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(groupKey)) return null;

        var group = await markdownCatalog.GetDocumentGroupAsync(groupKey);
        ct.ThrowIfCancellationRequested();
        if (group.FindBySourcePath(relativePath) is not { } document) return null;

        var content = await markdownCatalog.GetDocumentContentAsync(document);
        ct.ThrowIfCancellationRequested();
        return (document.Title, content);
    }

    /// <summary>
    /// Removes one document after optional feature handlers release owned resources.
    /// </summary>
    public async Task RemoveAsync(
        string knowledgeBaseId,
        string documentId,
        CancellationToken ct = default)
    {
        var canonicalKbId = KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId);
        var canonicalPath = KnowledgeDocumentPathPolicy.NormalizeRelativePath(documentId, nameof(documentId));
        var knowledgeBase = await GetKnowledgeBaseRequiredAsync(canonicalKbId, ct);
        var existing = await store.GetDocumentAsync(knowledgeBase.Id, canonicalPath, ct);
        if (existing is null)
        {
            return;
        }

        foreach (var handler in lifecycleHandlers)
        {
            await handler.OnDocumentRemovingAsync(knowledgeBase.Id, existing.Id, ct);
        }

        await sourceStore.DeleteContentAsync(knowledgeBase.Id, existing.Id, ct);
        await store.DeleteDocumentAsync(knowledgeBase.Id, existing.Id, ct);
        await RefreshStatisticsAsync(knowledgeBase, ct);
    }

    /// <summary>
    /// Clears all documents after optional feature handlers release owned resources.
    /// </summary>
    public async Task<int> ClearAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        var knowledgeBase = await GetKnowledgeBaseRequiredAsync(KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId), ct);
        foreach (var handler in lifecycleHandlers)
        {
            await handler.OnDocumentsClearingAsync(knowledgeBase.Id, ct);
        }

        await sourceStore.DeleteKnowledgeBaseAsync(knowledgeBase.Id, ct);
        var removedCount = await store.DeleteDocumentsAsync(knowledgeBase.Id, ct);
        knowledgeBase.DocumentCount = 0;
        knowledgeBase.ChunkCount = 0;
        await store.UpsertKnowledgeBaseAsync(knowledgeBase, ct);
        return removedCount;
    }

    private async Task<Models.KnowledgeBase> GetKnowledgeBaseRequiredAsync(
        string knowledgeBaseId,
        CancellationToken ct)
    {
        return await store.GetKnowledgeBaseAsync(knowledgeBaseId, ct)
               ?? throw new KeyNotFoundException($"Knowledge base '{knowledgeBaseId}' was not found.");
    }

    private async Task RefreshStatisticsAsync(Models.KnowledgeBase knowledgeBase, CancellationToken ct)
    {
        var documents = await store.GetDocumentInventoryAsync(knowledgeBase.Id, ct);
        knowledgeBase.DocumentCount = documents.Count;
        knowledgeBase.ChunkCount = documents.Sum(static document => Math.Max(0, document.ChunkCount));
        await store.UpsertKnowledgeBaseAsync(knowledgeBase, ct);
    }

    private static DocumentIndexState CreatePendingDocumentState(
        string knowledgeBaseId,
        string documentPath,
        string? documentName,
        string sourceKind,
        string? sourceGroupKey)
    {
        var resolvedName = string.IsNullOrWhiteSpace(documentName)
            ? KnowledgeDocumentPathPolicy.GetFileName(documentPath)
            : documentName.Trim();

        return new DocumentIndexState
        {
            KnowledgeBaseId = knowledgeBaseId,
            DocumentPath = documentPath,
            DocumentName = resolvedName,
            Status = DocumentStatus.Pending,
            SourceKind = sourceKind,
            SourceGroupKey = sourceGroupKey,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    private static InvalidOperationException DuplicateDocument(string knowledgeBaseId, string documentPath)
        => new($"Document '{documentPath}' already exists in knowledge base '{knowledgeBaseId}'.");

    private static string NormalizeRequiredText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value cannot be empty.", parameterName);
        }

        return value.Trim();
    }
}
