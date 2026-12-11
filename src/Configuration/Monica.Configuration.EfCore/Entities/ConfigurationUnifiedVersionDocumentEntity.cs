namespace Monica.Configuration.EfCore.Entities;

/// <summary>Restorable target document captured in a unified version.</summary>
public sealed class ConfigurationUnifiedVersionDocumentEntity
{
    public long Version { get; set; }
    public string DefinitionKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Category { get; set; }
    public string TargetSourceKey { get; set; } = "";
    public string? RawJson { get; set; }
}
