using System.Text.Json;
using Microsoft.Extensions.Options;
using Monica.Modules;

namespace Monica.AI.Storage.Providers;

/// <summary>Owns rooted, atomic file access shared by the AI file providers.</summary>
internal sealed class AIFileStore(IOptions<ModuleAIOption> options)
{
    private static readonly JsonSerializerOptions JSON_OPTIONS = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
    private readonly string _root = Path.GetFullPath(options.Value.StorageRootPath);

    public string GetPath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException("AI storage paths must be relative to the configured root.", nameof(relativePath));
        }

        var path = Path.GetFullPath(Path.Combine(_root, relativePath));
        var relative = Path.GetRelativePath(_root, path);
        if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new ArgumentException("AI storage paths cannot leave the configured root.", nameof(relativePath));
        }

        return path;
    }

    public T? Read<T>(string relativePath)
    {
        using var stream = AtomicFileStorage.OpenReadOrNull(GetPath(relativePath));
        if (stream is null)
        {
            return default;
        }

        return JsonSerializer.Deserialize<T>(stream, JSON_OPTIONS)
               ?? throw new InvalidDataException($"AI storage file '{relativePath}' contains no document.");
    }

    public async Task<T?> ReadAsync<T>(string relativePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var stream = AtomicFileStorage.OpenReadOrNull(GetPath(relativePath));
        if (stream is null)
        {
            return default;
        }

        return await JsonSerializer.DeserializeAsync<T>(stream, JSON_OPTIONS, ct)
               ?? throw new InvalidDataException($"AI storage file '{relativePath}' contains no document.");
    }

    public Task WriteAsync<T>(string relativePath, T value, CancellationToken ct = default)
        => AtomicFileStorage.WriteJsonAsync(GetPath(relativePath), value, JSON_OPTIONS, flushToDisk: true, ct);

    public Task<T> WithLockAsync<T>(
        string relativePath,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
        => AtomicFileStorage.WithLockAsync(GetPath(relativePath + ".lock"), action, ct);
}
