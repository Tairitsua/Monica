using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.Storage.Providers;
using Monica.Modules;
using Monica.Tool.Runtime;

namespace Monica.AI.KnowledgeBase.Providers;

/// <summary>File-backed source store keyed by canonical logical document identity.</summary>
internal sealed class FileKnowledgeDocumentSourceStore(IOptions<ModuleKnowledgeBaseOption> options)
    : IKnowledgeDocumentSourceStore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly string _rootPath = Path.GetFullPath(
        RuntimePathHelper.GetRelativePathInRunningPath(options.Value.UploadedDocumentSourceRootPath));

    // On Windows, replacing an open destination can fail even when the reader shares delete access.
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
            await AtomicFileStorage.WriteUtf8TextAsync(fullPath, content, ct);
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
            await using var stream = AtomicFileStorage.OpenReadOrNull(fullPath);
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            return await reader.ReadToEndAsync(ct);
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
            ct.ThrowIfCancellationRequested();
            File.Delete(fullPath);
        }
        catch (DirectoryNotFoundException) { }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        var kbDirectory = GetKnowledgeBaseDirectory(knowledgeBaseId);
        await _lock.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            Directory.Delete(kbDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException) { }
        finally
        {
            _lock.Release();
        }
    }

    private string GetContentFilePath(string knowledgeBaseId, string documentPath)
    {
        var kbDirectory = GetKnowledgeBaseDirectory(knowledgeBaseId);
        var canonicalPath = KnowledgeDocumentPathPolicy.NormalizeRelativePath(documentPath);
        var hash = Convert.ToHexStringLower(SHA256.HashData(StrictUtf8.GetBytes(canonicalPath)));
        return Path.Combine(kbDirectory, $"{hash}.txt");
    }

    private string GetKnowledgeBaseDirectory(string knowledgeBaseId)
        => Path.Combine(_rootPath, "_v2", $"kb-{KnowledgeBaseIdPolicy.RequireValid(knowledgeBaseId)}");
}
