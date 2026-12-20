using System.Text.Json;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;

namespace Monica.Configuration.EfCore.Stores.Support;

internal static class ConfigurationSnapshotMapper
{
    internal static ConfigurationSnapshotEntity ToEntity(ConfigurationSnapshotSummary summary)
    {
        return new ConfigurationSnapshotEntity
        {
            Version = summary.SnapshotId,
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

    internal static ConfigurationSnapshotSummary ToSummary(ConfigurationSnapshotEntity entity)
    {
        return new ConfigurationSnapshotSummary
        {
            SnapshotId = entity.Version,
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

    internal static ConfigurationSnapshotDocumentEntity ToEntity(long snapshotId, ConfigurationSnapshotDocument definition) => new()
    {
        Version = snapshotId, DefinitionKey = ConfigurationDefinitionKey.Normalize(definition.DefinitionKey),
        DisplayName = definition.DisplayName, Category = definition.Category, TargetSourceKey = definition.TargetSourceKey,
        RawJson = definition.RawJson
    };

    internal static ConfigurationSnapshotDocument ToDefinitionSnapshot(ConfigurationSnapshotDocumentEntity entity) => new()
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
