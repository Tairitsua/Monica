namespace Monica.AI.KnowledgeBase.Abstractions;

/// <summary>
/// Store for raw source document content used to rebuild chunk views in real time.
/// </summary>
/// <remarks>
/// <c>documentPath</c> is relative to the knowledge base's own directory and may name subdirectories. The built-in
/// file store sanitizes every segment, drops "." and ".." segments, and throws
/// <see cref="UnauthorizedAccessException"/> when a knowledge base ID or document path would still resolve
/// outside that directory.
/// </remarks>
public interface IKnowledgeDocumentSourceStore
{
    Task SaveContentAsync(
        string knowledgeBaseId,
        string documentPath,
        string content,
        CancellationToken ct = default);

    Task<string?> GetContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default);

    Task DeleteContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default);

    Task DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default);
}
