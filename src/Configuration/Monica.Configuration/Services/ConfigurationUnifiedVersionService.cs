using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal sealed class ConfigurationUnifiedVersionService(
    IConfigurationStore store,
    ConfigurationDefinitionResolver resolver,
    ConfigurationTargetReader targets,
    ConfigurationMutationGroupApplyService mutations,
    ConfigurationRuntimeContext runtime)
{
    internal Task<IReadOnlyList<ConfigurationUnifiedVersionSummary>> ListVersionsAsync(DateTimeOffset? from,
        DateTimeOffset? to, string? definitionKey, int limit, CancellationToken ct) =>
        store.ListVersionsAsync(from, to, definitionKey, limit, ct);

    internal Task<ConfigurationUnifiedVersionSnapshot?> GetVersionAsync(long version, CancellationToken ct) => store.GetVersionAsync(version, ct);

    private async Task<ConfigurationUnifiedVersionSnapshot> RequireVersionAsync(long version, CancellationToken ct) =>
        await store.GetVersionAsync(version, ct) ?? throw new KeyNotFoundException($"Unified version {version} was not found.");

    internal async Task<ConfigurationUnifiedVersionComparison> CompareVersionsAsync(long originVersion, long targetVersion, CancellationToken ct)
    {
        var origin = await RequireVersionAsync(originVersion, ct);
        var target = await RequireVersionAsync(targetVersion, ct);
        var previous = origin.Definitions.ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var next = target.Definitions.ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var changes = new List<ConfigurationUnifiedVersionDefinitionChange>();
        foreach (var key in previous.Keys.Concat(next.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var before = previous.GetValueOrDefault(key);
            var after = next.GetValueOrDefault(key);
            if (before is not null && after is not null && SameJson(before.RawJson, after.RawJson)
                && before.TargetSourceKey == after.TargetSourceKey) continue;
            changes.Add(new()
            {
                DefinitionKey = key, DisplayName = (after ?? before)!.DisplayName,
                OriginJson = before?.RawJson, TargetJson = after?.RawJson,
                ChangeKind = before is null ? ConfigurationUnifiedVersionDefinitionChangeKind.Added
                    : after is null ? ConfigurationUnifiedVersionDefinitionChangeKind.Removed : ConfigurationUnifiedVersionDefinitionChangeKind.Modified
            });
        }
        return new() { Origin = origin, Target = target, Changes = changes };
    }

    internal async Task<ConfigurationUnifiedVersionApplyPreview> PreviewRollbackAsync(long version, CancellationToken ct)
    {
        var plan = await PrepareAsync(version, ct);
        var preview = await mutations.PreviewAsync(plan.Request, ct, historical: true, observedTargets: plan.Documents);
        return new() { Version = version, Targets = plan.Changes, SkippedDefinitionKeys = plan.Skipped, Issues = preview.Issues };
    }

    internal async Task<ConfigurationUnifiedVersionRollbackResult> RollbackToVersionAsync(ConfigurationUnifiedVersionRollbackRequest request,
        ConfigurationMutationContext context, CancellationToken ct)
    {
        var plan = await PrepareAsync(request.Version, ct);
        var result = await mutations.ApplyAsync(plan.Request with { Label = request.Label ?? plan.Request.Label, Reason = request.Reason, Context = context },
            ct, historical: true, observedTargets: plan.Documents);
        return new()
        {
            Version = request.Version, MutationGroup = result.MutationGroup, ApplyResult = result,
            Results = result.Outcomes.Select(outcome => outcome.Result).OfType<ConfigurationMutationResult>().ToArray(),
            SkippedDefinitionKeys = plan.Skipped
        };
    }

    internal Task DeleteVersionAsync(long version, CancellationToken ct)
    {
        if (runtime.MaintenanceReadOnlyReason is { } reason) throw new InvalidOperationException(reason);
        return store.DeleteVersionAsync(version, ct);
    }

    private async Task<RollbackPlan> PrepareAsync(long version, CancellationToken ct)
    {
        var snapshot = await RequireVersionAsync(version, ct);
        var definitions = (await resolver.ResolveActiveAsync(snapshot.Definitions.Select(item => item.DefinitionKey).ToArray(), ct))
            .Where(pair => pair.Value.Kind == ConfigurationKind.Managed).ToDictionary(StringComparer.OrdinalIgnoreCase);
        var active = snapshot.Definitions.Where(item => definitions.ContainsKey(item.DefinitionKey)).ToArray();
        var skipped = snapshot.Definitions.Where(item => !definitions.ContainsKey(item.DefinitionKey)).Select(item => item.DefinitionKey).ToArray();
        var documents = await targets.ReadAsync(active.Select(item => definitions[item.DefinitionKey]).ToArray(), ct);
        var changes = new List<ConfigurationUnifiedVersionTargetChange>();
        var commands = new List<ConfigurationMutationCommand>();
        foreach (var item in active)
        {
            var target = documents[item.DefinitionKey];
            if (SameJson(target.RawJson, item.RawJson)) continue;
            changes.Add(new()
            {
                DefinitionKey = item.DefinitionKey, DisplayName = item.DisplayName, TargetSourceKey = target.SourceKey,
                CurrentRawJson = target.RawJson, TargetRawJson = item.RawJson,
                ExpectedVersion = target.Source is null ? target.Version ?? 0 : null, ExpectedRevision = target.Revision
            });
            commands.Add(new()
            {
                RequestId = item.DefinitionKey, DefinitionKey = item.DefinitionKey, LogicalPath = LogicalPath.Root,
                MutationKind = item.RawJson is null ? ConfigurationMutationKind.Remove : ConfigurationMutationKind.Set,
                Value = item.RawJson is null ? ConfigurationStoredValue.Null : ConfigurationStoredValue.FromJson(item.RawJson),
                ExpectedVersion = target.Source is null ? target.Version ?? 0 : null, ExpectedRevision = target.Revision
            });
        }
        return new(new() { Label = $"Restore configuration version {version}", Commands = commands }, documents, changes, skipped);
    }

    private static bool SameJson(string? first, string? second) => first is null || second is null
        ? first == second : ConfigurationJsonSemanticComparer.Equals(first, second);

    private sealed record RollbackPlan(ConfigurationMutationGroupApplyRequest Request,
        IReadOnlyDictionary<string, ConfigurationTargetDocument> Documents,
        IReadOnlyList<ConfigurationUnifiedVersionTargetChange> Changes, IReadOnlyList<string> Skipped);
}
