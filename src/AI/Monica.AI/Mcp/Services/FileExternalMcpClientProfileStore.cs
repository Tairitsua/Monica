using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Models;
using Monica.AI.Storage.Providers;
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
    private static readonly JsonSerializerOptions JSON_OPTIONS = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath = Path.GetFullPath(
        RuntimePathHelper.GetRelativePathInRunningPath(options.Value.ExternalMcpClientProfileStoreFilePath));

    /// <inheritdoc />
    public async Task<IReadOnlyList<ExternalMcpClientProfile>> LoadAsync(CancellationToken ct = default)
    {
        return (await ReadAsync(ct)).Select(static row => row.Profile).ToList();
    }

    /// <inheritdoc />
    public Task SaveAsync(ExternalMcpClientProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalized = profile.NormalizeForPersistence();

        return AtomicFileStorage.WithLockAsync(_filePath + ".lock", async token =>
        {
            var profiles = await ReadAsync(token);
            var existingIndex = profiles.FindIndex(entry =>
                string.Equals(entry.Profile.Name.Trim(), normalized.Name, StringComparison.OrdinalIgnoreCase));
            var replacement = new StoredProfile(normalized, JsonSerializer.SerializeToElement(normalized, JSON_OPTIONS));

            if (existingIndex >= 0)
            {
                profiles[existingIndex] = replacement;
            }
            else
            {
                profiles.Add(replacement);
            }

            await WriteAsync(profiles, token);
            return true;
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return AtomicFileStorage.WithLockAsync(_filePath + ".lock", async token =>
        {
            var profiles = await ReadAsync(token);
            var removed = profiles.RemoveAll(entry =>
                string.Equals(entry.Profile.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (removed == 0)
            {
                return false;
            }

            await WriteAsync(profiles, token);
            return true;
        }, ct);
    }

    private async Task<List<StoredProfile>> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var stream = AtomicFileStorage.OpenReadOrNull(_filePath);
        if (stream is null)
        {
            return [];
        }

        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = document.RootElement;
            ValidateObject(root, "$");
            if (!root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number) || number != 1)
            {
                throw Invalid("$.Version", "Expected schema version 1 as an integer.");
            }

            if (!root.TryGetProperty("Profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array)
            {
                throw Invalid("$.Profiles", "Expected an array.");
            }

            var rows = new List<StoredProfile>(profiles.GetArrayLength());
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in profiles.EnumerateArray())
            {
                var location = $"$.Profiles[{rows.Count}]";
                var profile = ReadProfile(row, location);
                if (!names.Add(profile.Name.Trim()))
                {
                    throw Invalid(location + ".Name", "Profile names must be unique.");
                }

                // Retain the original JSON values and enum representations for untouched sibling rows.
                rows.Add(new StoredProfile(profile, row.Clone()));
            }

            return rows;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid external MCP profile store '{_filePath}': {ex.Message}", ex);
        }
    }

    private static ExternalMcpClientProfile ReadProfile(JsonElement row, string location)
    {
        ValidateObject(row, location);
        if (!row.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(name.GetString()))
        {
            throw Invalid(location + ".Name", "Expected a non-empty string.");
        }

        foreach (var property in row.EnumerateObject())
        {
            var field = location + "." + property.Name;
            var value = property.Value;
            switch (property.Name)
            {
                case "Description":
                case "Endpoint":
                    if (value.ValueKind != JsonValueKind.String) throw Invalid(field, "Expected a string.");
                    break;
                case "Headers":
                    ValidateHeaders(value, field);
                    break;
                case "TransportMode":
                    ReadEnum<HttpTransportMode>(value, field);
                    break;
                case "ConnectionTimeoutSeconds":
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out _))
                        throw Invalid(field, "Expected an integer.");
                    break;
                case "IsAgentToolEnabled":
                case "IsUserManaged":
                case "IsEnabled":
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw Invalid(field, "Expected a boolean.");
                    break;
                case "Origin":
                    if (ReadEnum<ExternalMcpClientProfileOrigin>(value, field) != ExternalMcpClientProfileOrigin.User)
                        throw Invalid(field, "The file store can contain only user-managed profiles.");
                    break;
            }
        }

        // Connection validity is assessed during discovery, not here: invalid rows must remain editable.
        var profile = row.Deserialize<ExternalMcpClientProfile>(JSON_OPTIONS)!;
        return profile with { Headers = new(profile.Headers, StringComparer.OrdinalIgnoreCase) };
    }

    private static void ValidateObject(JsonElement value, string location)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid(location, "Expected an object.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name))
                throw Invalid(location + "." + property.Name, "Duplicate object properties are not allowed.");
        }
    }

    private static void ValidateHeaders(JsonElement value, string location)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid(location, "Expected an object.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in value.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(header.Name) || !names.Add(header.Name.Trim()))
                throw Invalid(location, "Header names must be non-empty and unique.");
            if (header.Value.ValueKind != JsonValueKind.String)
                throw Invalid(location, "Header values must be strings.");
        }
    }

    private static T ReadEnum<T>(JsonElement value, string location) where T : struct, Enum
    {
        if (value.ValueKind == JsonValueKind.String
            && Enum.TryParse<T>(value.GetString(), ignoreCase: true, out var named)
            && string.Equals(named.ToString(), value.GetString()?.Trim(), StringComparison.OrdinalIgnoreCase)
            && Enum.IsDefined(named))
        {
            return named;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            && Enum.ToObject(typeof(T), number) is T numeric && Enum.IsDefined(numeric))
        {
            return numeric;
        }

        throw Invalid(location, "Expected a defined enum name or integer value.");
    }

    private static JsonException Invalid(string location, string reason) => new($"{location}: {reason}");

    private async Task WriteAsync(IReadOnlyList<StoredProfile> profiles, CancellationToken ct)
    {
        await AtomicFileStorage.WriteJsonAsync(_filePath,
            new { Version = 1, Profiles = profiles.Select(static row => row.Json) },
            JSON_OPTIONS, flushToDisk: true, ct);
        logger.LogDebug("Saved external MCP client profiles to {Path}", _filePath);
    }

    private sealed record StoredProfile(ExternalMcpClientProfile Profile, JsonElement Json);
}
