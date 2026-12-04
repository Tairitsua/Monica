using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.Modules;
using Monica.Tool.Runtime;

namespace Monica.AI.KnowledgeBase.Providers;

/// <summary>
/// File-backed document source store.
/// </summary>
internal sealed class FileKnowledgeDocumentSourceStore(IOptions<ModuleKnowledgeBaseOption> options)
    : IKnowledgeDocumentSourceStore
{
    private readonly string _rootPath = Path.GetFullPath(
        RuntimePathHelper.GetRelativePathInRunningPath(options.Value.UploadedDocumentSourceRootPath));

    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task SaveContentAsync(
        string knowledgeBaseId,
        string documentPath,
        string content,
        CancellationToken ct = default)
    {
        var fullPath = GetContentFilePath(knowledgeBaseId, documentPath);

        await _lock.WaitAsync(ct);
        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(fullPath, content, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string?> GetContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        var fullPath = GetContentFilePath(knowledgeBaseId, documentPath);

        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(fullPath))
            {
                return null;
            }

            return await File.ReadAllTextAsync(fullPath, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteContentAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        var fullPath = GetContentFilePath(knowledgeBaseId, documentPath);

        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(fullPath))
            {
                return;
            }

            File.Delete(fullPath);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        var kbRoot = GetKnowledgeBaseRoot(knowledgeBaseId);

        await _lock.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(kbRoot))
            {
                return;
            }

            Directory.Delete(kbRoot, recursive: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Resolves the full path of one stored document. Throws <see cref="UnauthorizedAccessException"/> when the
    /// knowledge base ID or document path would resolve outside the knowledge base's own directory.
    /// </summary>
    private string GetContentFilePath(string knowledgeBaseId, string documentPath)
    {
        var knowledgeBaseRoot = GetKnowledgeBaseRoot(knowledgeBaseId);
        var normalizedPath = (documentPath ?? string.Empty).Replace('\\', '/').Trim('/');

        // Sanitize before dropping dot segments: trimming or character replacement can turn an
        // otherwise harmless segment into "." or "..".
        var segments = normalizedPath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(SanitizeSegment)
            .Where(segment => segment is not "." and not "..")
            .ToList();

        if (segments.Count == 0)
        {
            segments.Add("document");
        }

        var fileName = segments[^1];
        if (Path.GetExtension(fileName).Length == 0)
        {
            segments[^1] = $"{fileName}.txt";
        }

        var fullPath = Path.GetFullPath(Path.Combine(knowledgeBaseRoot, Path.Combine(segments.ToArray())));
        if (!fullPath.StartsWith(knowledgeBaseRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"Document path '{documentPath}' resolves outside the source directory of knowledge base '{knowledgeBaseId}'.");
        }

        return fullPath;
    }

    /// <summary>
    /// Resolves the directory that owns one knowledge base's content. The result ends with a directory separator,
    /// so prefix comparisons cannot accept a sibling directory that merely shares the same name prefix.
    /// </summary>
    private string GetKnowledgeBaseRoot(string knowledgeBaseId)
    {
        var root = EnsureTrailingDirectorySeparator(_rootPath);
        var knowledgeBaseRoot = EnsureTrailingDirectorySeparator(
            Path.GetFullPath(Path.Combine(root, SanitizeSegment(knowledgeBaseId))));

        // A sanitized "." resolves to the root itself and ".." to its parent; a knowledge base must own
        // a directory strictly below the root.
        if (!knowledgeBaseRoot.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || knowledgeBaseRoot.Length == root.Length)
        {
            throw new UnauthorizedAccessException(
                $"Knowledge base '{knowledgeBaseId}' has no source directory inside the configured document source root.");
        }

        return knowledgeBaseRoot;
    }

    private static string EnsureTrailingDirectorySeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static string SanitizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "_";
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var buffer = value.Trim().Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray();
        var sanitized = new string(buffer).Replace(':', '_');

        return string.IsNullOrWhiteSpace(sanitized) ? "_" : sanitized;
    }
}
