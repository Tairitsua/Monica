using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;
using Monica.Modules;

namespace Monica.Configuration.Services;

internal sealed class ConfigurationUnifiedVersionCoordinator(
    IConfigurationStore store,
    ConfigurationDefinitionResolver resolver,
    ConfigurationTargetReader targets,
    IOptions<ModuleConfigurationOption> options,
    IEnumerable<IConfigurationUnifiedVersionFilter> filters)
{
    internal async Task CaptureAsync(ConfigurationMutationGroup group, CancellationToken ct)
    {
        if (!options.Value.UnifiedVersionControl.Enabled) return;
        var definitions = (await resolver.GetMergedDefinitionsAsync(ct)).Where(definition => definition.Kind == ConfigurationKind.Managed
            && filters.Any(filter => filter.ShouldInclude(definition))).ToArray();
        if (!definitions.Any(definition => group.DefinitionKeys.Contains(definition.DefinitionKey, StringComparer.OrdinalIgnoreCase))) return;
        var documents = await targets.ReadAsync(definitions, ct);
        await store.AppendVersionAsync(new ConfigurationUnifiedVersionCreateRequest
        {
            MutationGroupId = group.GroupId, TriggerDefinitionKeys = group.DefinitionKeys, CreatedTime = group.CreatedTime,
            ModifierId = group.ModifierId, ModifierName = group.ModifierName, Reason = group.Reason,
            Definitions = definitions.Select(definition =>
            {
                var target = documents[definition.DefinitionKey];
                return new ConfigurationUnifiedVersionDefinitionSnapshot
                {
                    DefinitionKey = definition.DefinitionKey, DisplayName = definition.DisplayName, Category = definition.Category,
                    TargetSourceKey = target.SourceKey, RawJson = target.RawJson
                };
            }).ToArray()
        }, ct);
    }
}
