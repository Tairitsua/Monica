using Monica.Configuration.Models;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.State;

/// <summary>Retains staged target edits across visits to the workbench.</summary>
public sealed class ConfigurationStateStore
{
    private readonly Dictionary<(string DefinitionKey, LogicalPath Path), PendingChange> _changes = [];
    private readonly Dictionary<(string DefinitionKey, LogicalPath Path), ConfigurationValidationIssue> _issues = [];

    public event Action? Changed;

    public IReadOnlyList<PendingChange> GetPending() => _changes.Values
        .OrderBy(change => change.DefinitionDisplayName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(change => change.LogicalPath.ToCanonicalString(), StringComparer.Ordinal).ToArray();

    public IReadOnlyList<ConfigurationValidationIssue> GetValidationIssues() => _issues.Values.ToArray();

    public PendingChange? Get(string definitionKey, LogicalPath path) => _changes.GetValueOrDefault(Key(definitionKey, path));

    public ConfigurationValidationIssue? GetValidationIssue(string definitionKey, LogicalPath path) =>
        _issues.GetValueOrDefault(Key(definitionKey, path));

    public IReadOnlyList<PendingChange> GetScope(string definitionKey, LogicalPath scopePath) =>
        GetPending().Where(change => ConfigurationNodes.SameDefinition(change.DefinitionKey, definitionKey)
            && ConfigurationNodes.Contains(scopePath, change.LogicalPath)).ToArray();

    public void Stage(PendingChange change)
    {
        change = KeepTargetVersion(change, _changes.Values);
        // A parent replacement owns its descendants. Scope editors replace their complete set of edits together.
        UndoScopeCore(change.DefinitionKey, change.LogicalPath);
        _changes[Key(change.DefinitionKey, change.LogicalPath)] = change;
        Changed?.Invoke();
    }

    public void ReportValidationIssue(ConfigurationValidationIssue issue)
    {
        _issues[Key(issue.DefinitionKey!, issue.LogicalPath)] = issue;
        Changed?.Invoke();
    }

    public void ClearValidationIssue(string definitionKey, LogicalPath path)
    {
        if (_issues.Remove(Key(definitionKey, path))) Changed?.Invoke();
    }

    internal bool CanEditScope(string definitionKey, LogicalPath path) =>
        !_changes.Values.Any(change => ConfigurationNodes.SameDefinition(change.DefinitionKey, definitionKey)
            && change.LogicalPath.Depth < path.Depth && ConfigurationNodes.Contains(change.LogicalPath, path));

    public void ReplaceScope(string definitionKey, LogicalPath scopePath, IReadOnlyList<PendingChange> changes,
        IReadOnlyList<ConfigurationValidationIssue>? issues = null)
    {
        changes = changes.Select(change => KeepTargetVersion(change, _changes.Values)).ToArray();
        UndoScopeCore(definitionKey, scopePath);
        foreach (var change in changes) _changes[Key(change.DefinitionKey, change.LogicalPath)] = change;
        foreach (var issue in issues ?? []) _issues[Key(issue.DefinitionKey!, issue.LogicalPath)] = issue;
        Changed?.Invoke();
    }

    public int MergeImportDraft(ConfigurationJsonDraftResult draft)
    {
        var merged = 0;
        foreach (var change in draft.Changes)
        {
            if (!CanEditScope(change.DefinitionKey, change.LogicalPath)) continue;
            var incoming = KeepTargetVersion(change, _changes.Values);
            UndoScopeCore(change.DefinitionKey, change.LogicalPath);
            _changes[Key(change.DefinitionKey, change.LogicalPath)] = incoming;
            merged++;
        }
        foreach (var issue in draft.ValidationIssues) _issues[Key(issue.DefinitionKey!, issue.LogicalPath)] = issue;
        Changed?.Invoke();
        return merged;
    }

    public void Undo(string definitionKey, LogicalPath path)
    {
        var key = Key(definitionKey, path);
        if (_changes.Remove(key) | _issues.Remove(key)) Changed?.Invoke();
    }

    public void UndoChange(string definitionKey, LogicalPath path)
    {
        if (_changes.Remove(Key(definitionKey, path))) Changed?.Invoke();
    }

    public void UndoScope(string definitionKey, LogicalPath scopePath)
    {
        UndoScopeCore(definitionKey, scopePath);
        Changed?.Invoke();
    }

    /// <summary>Removes only the drafts actually committed, preserving any edits made while a save was in flight.</summary>
    internal void AcceptApplied(IReadOnlyList<PendingChange> submitted, ConfigurationMutationGroupApplyResult result)
    {
        var applied = result.Outcomes.Where(outcome => outcome.Status == ConfigurationMutationOutcomeStatus.Applied)
            .Select(outcome => outcome.RequestId).ToHashSet(StringComparer.Ordinal);
        foreach (var draft in submitted.Where(draft => applied.Contains(draft.RequestId)))
        {
            if (ReferenceEquals(Get(draft.DefinitionKey, draft.LogicalPath), draft))
                Undo(draft.DefinitionKey, draft.LogicalPath);
        }
    }

    public void Clear()
    {
        _changes.Clear();
        _issues.Clear();
        Changed?.Invoke();
    }

    private void UndoScopeCore(string definitionKey, LogicalPath scopePath)
    {
        foreach (var key in _changes.Keys.Where(key => ConfigurationNodes.SameDefinition(key.DefinitionKey, definitionKey)
                     && ConfigurationNodes.Contains(scopePath, key.Path)).ToArray()) _changes.Remove(key);
        foreach (var key in _issues.Keys.Where(key => ConfigurationNodes.SameDefinition(key.DefinitionKey, definitionKey)
                     && ConfigurationNodes.Contains(scopePath, key.Path)).ToArray()) _issues.Remove(key);
    }

    private static (string, LogicalPath) Key(string key, LogicalPath path) => (key.ToUpperInvariant(), path);

    private static PendingChange KeepTargetVersion(PendingChange change, IEnumerable<PendingChange> pending)
    {
        var existing = pending.FirstOrDefault(item => item.TargetKind == change.TargetKind
            && (change.TargetKind == ConfigurationMutationTargetKind.MonicaEffectiveStore
                ? ConfigurationNodes.SameDefinition(item.DefinitionKey, change.DefinitionKey)
                : ConfigurationNodes.SameDefinition(item.TargetSourceKey, change.TargetSourceKey)));
        return existing is null || existing.ExpectedVersion == change.ExpectedVersion && existing.ExpectedRevision == change.ExpectedRevision
            ? change : change with { ExpectedVersion = existing.ExpectedVersion, ExpectedRevision = existing.ExpectedRevision };
    }
}
