using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.Stores.File;

namespace Monica.Configuration.Services.Support;

/// <summary>Reads and atomically replaces one managed JSON file under a cross-process writer lease.</summary>
internal sealed class ConfigurationJsonFileSourceWriter
{
    internal static async Task<ManagedJsonFileSnapshot> ReadAsync(ManagedJsonConfigurationSourceRegistration source, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            await using var stream = new FileStream(source.PhysicalPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            bytes = buffer.ToArray();
        }
        catch (FileNotFoundException) when (source.Optional) { bytes = []; }
        catch (DirectoryNotFoundException) when (source.Optional) { bytes = []; }
        var revision = Convert.ToHexString(SHA256.HashData(bytes));
        var root = bytes.Length == 0 ? new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })
            : JsonNode.Parse(bytes.AsSpan(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0), new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!.AsObject();
        return new(root, revision);
    }

    internal static async Task<string> CommitAsync(ManagedJsonConfigurationSourceRegistration source, string? expectedRevision,
        IReadOnlyList<(string SectionPath, string? RawJson)> sections, CancellationToken ct)
    {
        var path = source.PhysicalPath!;
        await using var lease = await ConfigurationFileWriteLease.AcquireFileAsync(path + ".monica.lock", ct);
        var current = await ReadAsync(source, ct);
        if (expectedRevision is not null && !string.Equals(expectedRevision, current.Revision, StringComparison.OrdinalIgnoreCase))
            throw new ConfigurationConcurrencyConflictException($"Managed JSON file '{source.SourceKey}' changed. Expected revision {expectedRevision}, current revision {current.Revision}.");
        foreach (var (sectionPath, json) in sections)
            SetSection(current.Root, sectionPath, json);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(current.Root, ConfigurationPersistedJsonOptions.ReadableValue);
        await ConfigurationFileWriteLease.ReplaceAsync(path, bytes, ct);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal static string? ReadSection(JsonObject root, string sectionPath)
    {
        JsonNode? parent = root;
        var parts = sectionPath.Split(':');
        foreach (var part in parts)
        {
            if (parent is not JsonObject obj || !obj.TryGetPropertyValue(part, out parent)) return null;
        }
        return parent?.ToJsonString() ?? "null";
    }

    internal static void SetSection(JsonObject root, string sectionPath, string? json)
    {
        var parts = sectionPath.Split(':');
        var parent = root;
        for (var index = 0; index < parts.Length - 1; index++)
        {
            if (parent[parts[index]] is not JsonObject child)
            {
                if (json is null) return;
                child = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
                parent[parts[index]] = child;
            }
            parent = child;
        }
        if (json is null) parent.Remove(parts[^1]);
        else parent[parts[^1]] = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true });
    }
}

internal sealed record ManagedJsonFileSnapshot(JsonObject Root, string Revision);
