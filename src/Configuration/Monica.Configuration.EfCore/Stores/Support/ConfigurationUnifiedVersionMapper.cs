using System.Text.Json;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;

namespace Monica.Configuration.EfCore.Stores.Support;

internal static class ConfigurationUnifiedVersionMapper
{
    internal static ConfigurationUnifiedVersionEntity ToEntity(ConfigurationUnifiedVersionSummary summary)
    {
        return new ConfigurationUnifiedVersionEntity
        {
            Version = summary.Version,
            MutationGroupId = summary.MutationGroupId,
            TriggerDefinitionKeysJson = JsonSerializer.Serialize(
                summary.TriggerDefinitionKeys,
                ConfigurationPersistedJsonOptions.CompactValue),
            DefinitionKeysJson = JsonSerializer.Serialize(
                summary.DefinitionKeys,
                ConfigurationPersistedJsonOptions.CompactValue),
            DefinitionCount = summary.DefinitionCount,
            CreatedTime = summary.CreatedTime.UtcDateTime,
            ModifierId = summary.ModifierId,
            ModifierName = summary.ModifierName,
            Reason = summary.Reason
        };
    }

    internal static ConfigurationUnifiedVersionSummary ToSummary(ConfigurationUnifiedVersionEntity entity)
    {
        return new ConfigurationUnifiedVersionSummary
        {
            Version = entity.Version,
            MutationGroupId = entity.MutationGroupId,
            TriggerDefinitionKeys = JsonSerializer.Deserialize<IReadOnlyList<string>>(
                entity.TriggerDefinitionKeysJson,
                ConfigurationPersistedJsonOptions.CompactValue) ?? [],
            DefinitionKeys = JsonSerializer.Deserialize<IReadOnlyList<string>>(
                entity.DefinitionKeysJson,
                ConfigurationPersistedJsonOptions.CompactValue) ?? [],
            DefinitionCount = entity.DefinitionCount,
            CreatedTime = ConfigurationPersistenceValueConverter.ToUtcOffset(entity.CreatedTime),
            ModifierId = entity.ModifierId,
            ModifierName = entity.ModifierName,
            Reason = entity.Reason
        };
    }

    internal static ConfigurationUnifiedVersionDocumentEntity ToEntity(long version, ConfigurationUnifiedVersionDefinitionSnapshot definition) => new()
    {
        Version = version, DefinitionKey = ConfigurationDefinitionKey.Normalize(definition.DefinitionKey),
        DisplayName = definition.DisplayName, Category = definition.Category, TargetSourceKey = definition.TargetSourceKey,
        RawJson = definition.RawJson
    };

    internal static ConfigurationUnifiedVersionDefinitionSnapshot ToDefinitionSnapshot(ConfigurationUnifiedVersionDocumentEntity entity) => new()
    {
        DefinitionKey = entity.DefinitionKey, DisplayName = entity.DisplayName, Category = entity.Category,
        TargetSourceKey = entity.TargetSourceKey, RawJson = entity.RawJson
    };

    internal static IReadOnlyList<string> NormalizeKeys(IEnumerable<string> keys)
    {
        return keys
            .Where(static key => !string.IsNullOrWhiteSpace(key))
            .Select(ConfigurationDefinitionKey.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
