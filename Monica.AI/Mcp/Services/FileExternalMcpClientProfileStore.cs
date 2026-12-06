using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Models;
using Monica.Modules;
using Monica.Tool.Runtime;

namespace Monica.AI.Mcp.Services;

/// <summary>
/// File-backed store for runtime-managed external MCP client profiles.
/// </summary>
internal sealed class FileExternalMcpClientProfileStore(
    IOptions<ModuleMcpOption> options,
    ILogger<FileExternalMcpClientProfileStore> logger) : IExternalMcpClientProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath =
        RuntimePathHelper.GetRelativePathInRunningPath(options.Value.ExternalMcpClientProfileStoreFilePath);

    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ExternalMcpClientProfile>> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            return await ReadAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(ExternalMcpClientProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalized = profile.Normalize(ExternalMcpClientProfileOrigin.User);
        normalized.Validate();

        await _lock.WaitAsync(ct);
        try
        {
            var profiles = (await ReadAsync(ct)).ToList();
            var existingIndex = profiles.FindIndex(entry =>
                string.Equals(entry.Name, normalized.Name, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                profiles[existingIndex] = normalized;
            }
            else
            {
                profiles.Add(normalized);
            }

            await WriteAsync(profiles, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await _lock.WaitAsync(ct);
        try
        {
            var profiles = (await ReadAsync(ct)).ToList();
            var removed = profiles.RemoveAll(entry =>
                string.Equals(entry.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (removed == 0)
            {
                return false;
            }

            await WriteAsync(profiles, ct);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IReadOnlyList<ExternalMcpClientProfile>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        var json = await File.ReadAllTextAsync(_filePath, ct);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var payload = JsonSerializer.Deserialize<ExternalMcpClientProfileStorePayload>(json, JsonOptions)
                          ?? new ExternalMcpClientProfileStorePayload();
            return Normalize(payload.Profiles);
        }
        catch (JsonException ex)
        {
            // Treating an unreadable store as empty would let the next save overwrite the profiles it still holds.
            throw new InvalidDataException(
                $"External MCP client profile store '{_filePath}' is not valid JSON and was left unchanged. "
                + "Restore it from a backup, or remove it to start with an empty profile list.",
                ex);
        }
    }

    private async Task WriteAsync(IReadOnlyList<ExternalMcpClientProfile> profiles, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        var payload = new ExternalMcpClientProfileStorePayload
        {
            Version = 1,
            Profiles = Normalize(profiles).ToList()
        };
        var temporaryPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, payload, JsonOptions, ct);
                await stream.FlushAsync(ct);
                stream.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            // Replacing through a same-directory rename publishes only complete documents; an interrupted
            // save leaves the previous document in place instead of a truncated file.
            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            RemoveTemporaryFile(temporaryPath);
        }

        logger.LogDebug("Saved external MCP client profiles to {Path}", _filePath);
    }

    private void RemoveTemporaryFile(string temporaryPath)
    {
        try
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup must not replace the failure that is already propagating, such as a cancellation.
            logger.LogWarning(ex, "Could not remove the temporary external MCP client profile store file {Path}.",
                temporaryPath);
        }
    }

    private static IReadOnlyList<ExternalMcpClientProfile> Normalize(IEnumerable<ExternalMcpClientProfile>? profiles)
    {
        return (profiles ?? [])
            .Where(static profile => !string.IsNullOrWhiteSpace(profile.Name))
            .Select(static profile => profile.Normalize(ExternalMcpClientProfileOrigin.User))
            .GroupBy(static profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.Last())
            .OrderBy(static profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
