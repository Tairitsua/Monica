namespace Monica.AI.KnowledgeBase.Abstractions;

/// <summary>
/// Store for raw source document content used to rebuild chunk views in real time.
/// </summary>
/// <remarks>
/// Keys are the resolved canonical pair (<c>knowledgeBaseId</c>, <c>documentPath</c>). The inventory resolves
/// case-insensitive caller aliases to the stored document identity; this store uses that exact identity, not alias
/// lookups or physical relative paths. Document paths follow <see cref="Models.KnowledgeDocumentPathPolicy"/>.
/// The host must serialize conflicting mutations of the same document or knowledge base.
/// </remarks>
public interface IKnowledgeDocumentSourceStore
{
    /// <summary>Publishes the complete source snapshot for a resolved document, replacing its previous content.</summary>
    Task SaveContentAsync(
        string knowledgeBaseId,
        string documentPath,
        string content,
        CancellationToken ct = default);

    /// <summary>Reads the resolved document's source snapshot, returning null when it is missing.</summary>
    Task<string?> GetContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default);

    /// <summary>Deletes the resolved document's source snapshot; missing content is a no-op.</summary>
    Task DeleteContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default);

    /// <summary>Deletes all source snapshots in the resolved knowledge base; missing storage is a no-op.</summary>
    Task DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default);
}
