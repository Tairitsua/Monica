using System.Text.Json.Nodes;

namespace Monica.Configuration.UI.Models;

/// <summary>A package of projected write-target documents for transfer between environments.</summary>
public sealed record ConfigurationExportDocument
{
    public const int CURRENT_FORMAT_VERSION = 2;
    public int FormatVersion { get; init; } = CURRENT_FORMAT_VERSION;
    public DateTimeOffset ExportedAt { get; init; }
    public string? ExportedBy { get; init; }
    public string? SystemVersion { get; init; }
    public string? EnvironmentName { get; init; }
    public bool IncludeSensitive { get; init; }
    public IReadOnlyList<ConfigurationExportDefinition> Definitions { get; init; } = [];
}

public sealed record ConfigurationExportDefinition
{
    public required string DefinitionKey { get; init; }
    public required string DisplayName { get; init; }
    public string? Category { get; init; }
    public string? TargetSourceKey { get; init; }
    public bool IsUnpersisted { get; init; }
    public JsonNode? Value { get; init; }
    public IReadOnlyList<string> RedactedPaths { get; init; } = [];
}
