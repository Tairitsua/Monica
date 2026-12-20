using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

/// <summary>Resolves one capture scope. Store-only changes use the store transaction, external files are observed separately.</summary>
internal sealed class ConfigurationSnapshotCoordinator(
    IConfigurationSnapshotStore snapshots,
    ConfigurationDefinitionResolver resolver,
    ConfigurationTargetReader targets,
    ConfigurationSnapshotOptions options)
{
    internal async Task<ConfigurationDefinition[]> SelectAsync(IReadOnlyList<string>? changes, CancellationToken ct)
    {
        if (changes is not null && !options.CaptureOnChange) return [];
        var selected = (await resolver.GetMergedDefinitionsAsync(ct))
            .Where(definition => definition.Kind == ConfigurationKind.Managed && options.Include(definition)).ToArray();
        if (changes is not null && !selected.Any(definition =>
                changes.Contains(definition.DefinitionKey, StringComparer.OrdinalIgnoreCase))) return [];
        return selected;
    }

    internal Task<ConfigurationMutationBatchCommitResult> CommitAsync(ConfigurationMutationBatchCommitRequest request,
        ConfigurationDefinition[] scope, CancellationToken ct) =>
        snapshots.CommitWithSnapshotAsync(request, Describe(scope, request.MutationGroup), ct);

    internal async Task<ConfigurationSnapshotDetail> CaptureAsync(ConfigurationDefinition[] scope,
        ConfigurationMutationGroup? group, ConfigurationMutationContext? caller, CancellationToken ct)
    {
        if (scope.Length == 0) throw new InvalidOperationException("No Managed definitions match the snapshot scope.");
        var snapshot = Describe(scope, group, caller);
        if (scope.All(targets.IsStoreTarget))
            return await snapshots.CaptureStoreSnapshotAsync(snapshot, ct);

        var observed = await targets.ReadAsync(scope, ct);
        return await snapshots.AppendSnapshotAsync(snapshot with
        {
            Definitions = snapshot.Definitions.Select(entry =>
            {
                var target = observed[entry.DefinitionKey];
                return entry with { TargetSourceKey = target.SourceKey, RawJson = target.RawJson };
            }).ToArray()
        }, ct);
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
            DefinitionKey = definition.DefinitionKey, DisplayName = definition.DisplayName, Category = definition.Category,
            TargetSourceKey = ConfigurationTargetReader.STORE_SOURCE_KEY
        }).ToArray()
    };
}
