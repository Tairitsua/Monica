using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

/// <summary>Resolves one capture scope. Store-only changes use the store transaction, external files are observed separately.</summary>
internal sealed class ConfigurationSnapshotCoordinator(
    IConfigurationSnapshotStore snapshots,
    IConfigurationDefinitionRegistry registry,
    ConfigurationSnapshotOptions options)
{
    internal ConfigurationDefinition[] Select() => registry.GetAll()
        .Where(definition => definition.Kind == ConfigurationKind.Managed && options.Include(definition)).ToArray();

    internal ConfigurationSnapshotWrite? ForGroup(ConfigurationMutationGroup group)
    {
        if (!options.CaptureOnChange) return null;
        var scope = Select();
        return scope.Any(definition => group.DefinitionKeys.Contains(definition.DefinitionKey, StringComparer.OrdinalIgnoreCase))
            ? Describe(scope, group) : null;
    }

    internal Task<ConfigurationSnapshotDetail> CaptureAsync(ConfigurationDefinition[] scope,
        ConfigurationMutationGroup? group, ConfigurationMutationContext? caller, CancellationToken ct)
    {
        if (scope.Length == 0) throw new InvalidOperationException("No Managed definitions match the snapshot scope.");
        return snapshots.CaptureStoreSnapshotAsync(Describe(scope, group, caller), ct);
    }

    private static ConfigurationSnapshotWrite Describe(ConfigurationDefinition[] scope,
        ConfigurationMutationGroup? group, ConfigurationMutationContext? caller = null) => new()
    {
        MutationGroupId = group?.GroupId,
        TriggerDefinitionKeys = group?.DefinitionKeys ?? [],
        ModifierId = group?.ModifierId ?? caller?.ModifierId,
        ModifierName = group?.ModifierName ?? caller?.ModifierName,
        Reason = group?.Reason ?? caller?.Reason,
        Definitions = scope.Select(definition => new ConfigurationSnapshotDocument
        {
            DefinitionKey = definition.DefinitionKey, DisplayName = definition.DisplayName, Category = definition.Category
        }).ToArray()
    };
}
