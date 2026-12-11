using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.Models;

namespace Monica.Configuration.EfCore.Stores.Support;

internal static class ConfigurationEffectiveValueMapper
{
    internal static ConfigurationEffectiveValueDocument ToDocument(ConfigurationEffectiveValueEntity entity)
    {
        return new ConfigurationEffectiveValueDocument
        {
            DefinitionKey = entity.DefinitionKey,
            Json = entity.Json,
            Version = entity.Version,
            SchemaVersion = entity.SchemaVersion,
            LastModifiedTime = ConfigurationPersistenceValueConverter.ToUtcOffset(entity.LastModifiedTime),
            LastModifierId = entity.LastModifierId,
            LastModifierName = entity.LastModifierName
        };
    }

}
