using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal sealed class ConfigurationSnapshotService(
    IConfigurationSnapshotStore store,
    ConfigurationSnapshotOptions options,
    IConfigurationDefinitionRegistry registry,
    ConfigurationTargetReader targets,
    ConfigurationMutationGroupApplyService mutations,
    ConfigurationRuntimeContext runtime)
{
    internal async Task<ConfigurationSnapshotDetail> RequireSnapshotAsync(long snapshotId, CancellationToken ct) =>
        await store.GetSnapshotAsync(snapshotId, ct) ?? throw new KeyNotFoundException($"Snapshot {snapshotId} was not found.");

    internal async Task<ConfigurationSnapshotComparison> CompareAsync(long originId, long targetId, CancellationToken ct)
    {
        var origin = await RequireSnapshotAsync(originId, ct);
        var target = await RequireSnapshotAsync(targetId, ct);
        var previous = origin.Definitions.ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var next = target.Definitions.ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var changes = new List<ConfigurationSnapshotDefinitionChange>();
        foreach (var key in previous.Keys.Concat(next.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var before = previous.GetValueOrDefault(key);
            var after = next.GetValueOrDefault(key);
            if (before is not null && after is not null && SameJson(before.RawJson, after.RawJson)) continue;
            changes.Add(new()
            {
                DefinitionKey = key, DisplayName = (after ?? before)!.DisplayName,
                OriginJson = before?.RawJson, TargetJson = after?.RawJson,
                ChangeKind = before is null ? ConfigurationSnapshotDefinitionChangeKind.Added
                    : after is null ? ConfigurationSnapshotDefinitionChangeKind.Removed : ConfigurationSnapshotDefinitionChangeKind.Modified
            });
        }
        return new() { Origin = origin, Target = target, Changes = changes };
    }

    internal async Task<ConfigurationSnapshotRestorePreview> PreviewRestoreAsync(long snapshotId, CancellationToken ct)
    {
        var plan = await PrepareAsync(snapshotId, ct);
        var preview = await mutations.PreviewAsync(plan.Request, ct, historical: true, observedTargets: plan.Documents);
        return new()
        {
            SnapshotId = snapshotId, Targets = plan.Changes, SkippedDefinitionKeys = plan.Skipped, Issues = preview.Issues,
            Impact = preview.Impact,
            ExpectedVersions = plan.Documents.ToDictionary(pair => pair.Key, pair => pair.Value.Version ?? 0, StringComparer.OrdinalIgnoreCase)
        };
    }

    internal async Task<ConfigurationSnapshotRestoreResult> RestoreAsync(ConfigurationSnapshotRestoreRequest request, ConfigurationMutationContext caller, CancellationToken ct)
    {
        var plan = await PrepareAsync(request.SnapshotId, ct);
        var expected = ConfigurationReview.RequireVersions(request.ExpectedVersions, plan.Documents);
        var result = await mutations.ApplyAsync(plan.Request with { Label = request.Label ?? plan.Request.Label, Reason = request.Reason, Context = caller },
            ct, historical: true, observedTargets: plan.Documents, expectedVersions: expected);
        return new()
        {
            SnapshotId = request.SnapshotId, MutationGroup = result.MutationGroup, ApplyResult = result,
            Results = result.Outcomes.Select(outcome => outcome.Result).OfType<ConfigurationMutationResult>().ToArray(),
            SkippedDefinitionKeys = plan.Skipped
        };
    }

    internal Task DeleteSnapshotAsync(long snapshotId, CancellationToken ct)
    {
        if (runtime.MaintenanceReadOnlyReason is { } reason) throw new InvalidOperationException(reason);
        return store.DeleteSnapshotAsync(snapshotId, ct, options.ProtectLatest);
    }

    private async Task<RollbackPlan> PrepareAsync(long snapshotId, CancellationToken ct)
    {
        var snapshot = await RequireSnapshotAsync(snapshotId, ct);
        var definitions = registry.GetAll().Where(definition => definition.Kind == ConfigurationKind.Managed)
            .ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var active = snapshot.Definitions.Where(item => definitions.ContainsKey(item.DefinitionKey)).ToArray();
        var skipped = snapshot.Definitions.Where(item => !definitions.ContainsKey(item.DefinitionKey)).Select(item => item.DefinitionKey).ToArray();
        var documents = await targets.ReadAsync(active.Select(item => definitions[item.DefinitionKey]).ToArray(), ct);
        var changes = new List<ConfigurationSnapshotTargetChange>();
        var commands = new List<ConfigurationMutationCommand>();
        foreach (var item in active)
        {
            var target = documents[item.DefinitionKey];
            if (SameJson(target.RawJson, item.RawJson)) continue;
            changes.Add(new()
            {
                DefinitionKey = item.DefinitionKey, DisplayName = item.DisplayName,
                CurrentRawJson = target.RawJson, TargetRawJson = item.RawJson,
                ExpectedVersion = target.Version ?? 0
            });
            commands.Add(new()
            {
                RequestId = item.DefinitionKey, DefinitionKey = item.DefinitionKey, LogicalPath = LogicalPath.Root,
                MutationKind = item.RawJson is null ? ConfigurationMutationKind.Remove : ConfigurationMutationKind.Set,
                Value = item.RawJson is null ? ConfigurationStoredValue.Null : ConfigurationStoredValue.FromJson(item.RawJson),
                ExpectedVersion = target.Version ?? 0
            });
        }
        return new(new() { Label = $"Restore configuration snapshot {snapshotId}", Commands = commands }, documents, changes, skipped);
    }

    private static bool SameJson(string? first, string? second) => first is null || second is null
        ? first == second : ConfigurationJsonSemanticComparer.Equals(first, second);

    private sealed record RollbackPlan(ConfigurationMutationGroupApplyRequest Request,
        IReadOnlyDictionary<string, ConfigurationTargetDocument> Documents,
        IReadOnlyList<ConfigurationSnapshotTargetChange> Changes, IReadOnlyList<string> Skipped);
}
