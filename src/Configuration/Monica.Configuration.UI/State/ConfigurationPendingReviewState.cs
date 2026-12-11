using Monica.Configuration.Models;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.State;

public sealed class ConfigurationPendingReviewState
{
    private readonly List<PendingChange> _changes;
    private readonly List<ConfigurationValidationIssue> _issues;

    public ConfigurationPendingReviewState(IReadOnlyList<PendingChange> changes, IReadOnlyList<ConfigurationValidationIssue> issues)
    {
        _changes = changes.ToList();
        _issues = issues.ToList();
    }

    public IReadOnlyList<PendingChange> Changes => _changes;
    public IReadOnlyList<ConfigurationValidationIssue> ValidationIssues => _issues;
    public IReadOnlyList<string> Definitions => _changes.Select(change => change.DefinitionKey)
        .Concat(_issues.Select(issue => issue.DefinitionKey).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public bool HasItems => _changes.Count + _issues.Count > 0;

    public bool Undo(ConfigurationPendingReviewUndoRequest request)
    {
        bool Matches(string? key, LogicalPath path) => ConfigurationNodes.SameDefinition(key, request.DefinitionKey)
            && (request.Target == ConfigurationPendingReviewUndoTarget.Definition || path.Equals(request.LogicalPath));
        var removed = request.Target != ConfigurationPendingReviewUndoTarget.ValidationIssue
            ? _changes.RemoveAll(change => Matches(change.DefinitionKey, change.LogicalPath)) : 0;
        if (request.Target != ConfigurationPendingReviewUndoTarget.Change)
            removed += _issues.RemoveAll(issue => Matches(issue.DefinitionKey, issue.LogicalPath));
        return removed > 0;
    }

    public ConfigurationImportReport Filter(ConfigurationImportReport report) => report with
    {
        Drafts = report.Drafts.Select(draft => draft with
        {
            Changes = draft.Changes.Where(_changes.Contains).ToArray(),
            ValidationIssues = draft.ValidationIssues.Where(_issues.Contains).ToArray()
        }).Where(draft => draft.HasState).ToArray()
    };
}
