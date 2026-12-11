using Monica.Configuration.Models;

namespace Monica.Configuration.EfCore.Entities;

/// <summary>Persisted raw Monica Store document and optimistic concurrency version.</summary>
public sealed class ConfigurationEffectiveValueEntity
{
    internal static ConfigurationEffectiveValueEntity Create(string definitionKey) => new()
    {
        DefinitionKey = ConfigurationDefinitionKey.Normalize(definitionKey)
    };

    public string DefinitionKey { get; set; } = "";
    public string Json { get; set; } = "{}";
    public long Version { get; set; }
    public int SchemaVersion { get; set; }
    public DateTime LastModifiedTime { get; set; }
    public string? LastModifierId { get; set; }
    public string? LastModifierName { get; set; }

    internal void Apply(string normalizedJson, int schemaVersion, DateTime modifiedTime, string? modifierId, string? modifierName)
    {
        Json = normalizedJson;
        Version++;
        SchemaVersion = schemaVersion;
        LastModifiedTime = modifiedTime;
        LastModifierId = modifierId;
        LastModifierName = modifierName;
    }
}
