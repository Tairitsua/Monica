namespace Monica.Configuration.Models;

/// <summary>A value and its winning provider captured together from the host configuration debug view.</summary>
/// <param name="Path">Full Microsoft configuration key.</param>
/// <param name="Value">Raw value for callers with Configuration.ViewSensitive. Unmarked values can contain credentials.</param>
/// <param name="Source">Winning provider when the host exposes a configuration root.</param>
/// <param name="DefinitionKey">Most specific locally registered definition for this key, if any.</param>
/// <param name="IsSensitive">Whether any matching local definition marks the path or an ancestor sensitive.</param>
public sealed record ConfigurationDebugEntry(string Path, string? Value, ConfigurationSourceDescriptor? Source,
    string? DefinitionKey, bool IsSensitive);
