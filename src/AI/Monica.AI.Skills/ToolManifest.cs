using System.Text.Json;
using System.Text.Json.Serialization;
using Monica.Core.Authorization.Models;

namespace Monica.AI.Skills;

/// <summary>Origin of a tool discovered for a publication.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ToolOrigin>))]
public enum ToolOrigin { Skill, Facade, Operation, Server }

/// <summary>Host selection result before caller-specific authorization.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ToolDisposition>))]
public enum ToolDisposition
{
    Published, NotSelected, Excluded, ExcludedByTrait, Disabled, MissingModule,
    NoPublicBinding, InactiveRole, UnsupportedInput, UnsupportedOutput, NoApplicationContract
}

/// <summary>A diagnostic row. Schemas are materialized only for published tools.</summary>
public sealed record ToolManifestEntry(
    string Id, string Name, ToolOrigin Origin, string Owner, string Method, ToolDisposition Disposition,
    string? Role = null, string? Permission = null, PermissionTraits Traits = PermissionTraits.None,
    bool? ReadOnly = null, string? Description = null, JsonElement? InputSchema = null,
    JsonElement? OutputSchema = null, string? Client = null, string? Route = null);

/// <summary>One change to a published contract. A missing side means addition or removal.</summary>
public sealed record ToolChange(string Id, ToolManifestEntry? Before, ToolManifestEntry? After);

/// <summary>Deterministic host selection report suitable for JSON export and CI comparison.</summary>
public sealed record ToolManifest(string Endpoint, IReadOnlyList<ToolManifestEntry> Entries)
{
    /// <summary>Compares published IDs and contract metadata, including structural schema changes.</summary>
    public IReadOnlyList<ToolChange> CompareTo(ToolManifest next)
    {
        var before = Published(this);
        var after = Published(next);
        var changes = new List<ToolChange>();
        foreach (var id in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            var previous = before.GetValueOrDefault(id);
            var current = after.GetValueOrDefault(id);
            if (previous is null || current is null ||
                previous with { InputSchema = null, OutputSchema = null } !=
                current with { InputSchema = null, OutputSchema = null } ||
                !Same(previous.InputSchema, current.InputSchema) || !Same(previous.OutputSchema, current.OutputSchema))
                changes.Add(new(id, previous, current));
        }
        return changes;

        static Dictionary<string, ToolManifestEntry> Published(ToolManifest manifest) =>
            manifest.Entries.Where(e => e.Disposition == ToolDisposition.Published).ToDictionary(e => e.Id);
        static bool Same(JsonElement? x, JsonElement? y) =>
            x is null ? y is null : y is not null && JsonElement.DeepEquals(x.Value, y.Value);
    }
}
