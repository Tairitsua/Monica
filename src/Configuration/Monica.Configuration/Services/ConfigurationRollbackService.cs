using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal sealed class ConfigurationRollbackService(
    IConfigurationStore store,
    ConfigurationMutationGroupApplyService mutations,
    IConfigurationDefinitionRegistry registry,
    ConfigurationTargetReader targets,
    ConfigurationEffectiveValueDocumentEditor editor)
{
    internal async Task<ConfigurationHistoryRollbackPreview> PreviewHistoriesAsync(IReadOnlyList<string> historyIds, CancellationToken ct)
    {
        var rows = await GetHistoriesAsync(historyIds, ct);
        var plan = await PrepareAsync(rows, new(), "Preview history rollback", ct);
        var preview = await mutations.PreviewAsync(plan.Request, ct, historical: true, observedTargets: plan.Targets);
        return new()
        {
            Issues = preview.Issues,
            Impact = preview.Impact,
            ExpectedVersions = plan.Targets.ToDictionary(pair => pair.Key, pair => pair.Value.Version ?? 0, StringComparer.OrdinalIgnoreCase),
            CurrentValuesByHistoryId = rows.ToDictionary(row => row.HistoryId, row =>
            {
                var target = plan.Targets.GetValueOrDefault(row.DefinitionKey);
                return target is null || ConfigurationSchemaNavigator.ResolveNode(target.Definition.Root, row.LogicalPath) is null
                    ? null : editor.ReadValue(target.Definition, target.RawJson, row.LogicalPath);
            }, StringComparer.OrdinalIgnoreCase)
        };
    }

    internal async Task<ConfigurationMutationGroupApplyResult> RollbackHistoriesAsync(IReadOnlyList<string> historyIds,
        IReadOnlyDictionary<string, long> versions, ConfigurationMutationContext context, CancellationToken ct)
    {
        var rows = await GetHistoriesAsync(historyIds, ct);
        return await ApplyRowsAsync(rows, context, $"Rollback {rows.Count} configuration changes", versions, null, ct);
    }

    internal async Task<ConfigurationMutationGroupApplyResult> RollbackGroupAsync(string groupId, IReadOnlyDictionary<string, long> versions, ConfigurationMutationContext context, CancellationToken ct)
    {
        var group = await store.GetGroupAsync(groupId, ct) ?? throw new KeyNotFoundException($"Mutation group '{groupId}' was not found.");
        var rows = await store.QueryHistoryAsync(null, null, null, null, groupId, ct);
        return await ApplyRowsAsync(rows, context, $"Rollback {group.Label}", versions, groupId, ct);
    }

    private async Task<ConfigurationMutationGroupApplyResult> ApplyRowsAsync(IReadOnlyList<ConfigurationValueHistory> rows,
        ConfigurationMutationContext context, string label, IReadOnlyDictionary<string, long> versions, string? sourceGroup, CancellationToken ct)
    {
        var plan = await PrepareAsync(rows, context, label, ct);
        var expected = ConfigurationReview.RequireVersions(versions, plan.Targets);
        return await mutations.ApplyAsync(plan.Request, ct, historical: true, observedTargets: plan.Targets,
            expectedVersions: expected, revertsGroupId: sourceGroup);
    }

    private async Task<IReadOnlyList<ConfigurationValueHistory>> GetHistoriesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var rows = await store.GetHistoriesByIdsAsync(distinct, ct);
        if (rows.Count != distinct.Length) throw new KeyNotFoundException("One or more configuration histories were not found.");
        return rows;
    }

    private async Task<RollbackPlan> PrepareAsync(IReadOnlyList<ConfigurationValueHistory> rows,
        ConfigurationMutationContext context, string label, CancellationToken ct)
    {
        var keys = rows.Select(row => row.DefinitionKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var definitions = registry.GetAll().Where(definition => definition.Kind == ConfigurationKind.Managed)
            .ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var documents = await targets.ReadAsync(keys.Where(definitions.ContainsKey).Select(key => definitions[key]).ToArray(), ct);
        var commands = rows.OrderByDescending(row => row.ModifiedTime).ThenByDescending(row => row.Version)
            .ThenByDescending(row => row.HistoryId, StringComparer.Ordinal).Select(row =>
            {
                var target = documents.GetValueOrDefault(row.DefinitionKey);
                return new ConfigurationMutationCommand
                {
                    RequestId = row.HistoryId, DefinitionKey = row.DefinitionKey, LogicalPath = row.LogicalPath,
                    MutationKind = row.OldValue is null ? ConfigurationMutationKind.Remove : ConfigurationMutationKind.Set,
                    Value = row.OldValue ?? ConfigurationStoredValue.Null,
                ExpectedVersion = target?.Version ?? 0
                };
            }).ToArray();
        return new(new() { Label = label, Context = context with { MutationGroupId = null }, Commands = commands }, documents);
    }

    private sealed record RollbackPlan(ConfigurationMutationGroupApplyRequest Request,
        IReadOnlyDictionary<string, ConfigurationTargetDocument> Targets);
}
