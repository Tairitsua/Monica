using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.Pages;

public partial class ConfigurationHistoryPage
{
    private int _selectedTab;

    private void NavigateToGroupDefinition(string definitionKey) => NavigateToDefinition(definitionKey, null);

    private readonly HashSet<string> ExpandedHistory = new(StringComparer.Ordinal);
    private IEnumerable<(ConfigurationHistoryDisplayRow Row, int BatchSize, bool IsDetail)> VisibleHistory
    {
        get
        {
            foreach (var batch in _displayHistory)
            {
                if (!batch.IsCollapsed || !ExpandedHistory.Contains(batch.Id))
                {
                    yield return (batch, batch.Rows.Count, false);
                    continue;
                }

                // Expanded rows always inspect, select and revert a single field, including the first one.
                foreach (var detail in batch.Rows)
                {
                    var first = detail.HistoryId == batch.Id;
                    yield return (new ConfigurationHistoryDisplayRow(detail.HistoryId, detail.LogicalPath, [detail], false),
                        first ? batch.Rows.Count : 1, !first);
                }
            }
        }
    }

    private string BatchSummary(ConfigurationHistoryDisplayRow batch)
    {
        var paths = string.Join(" · ", batch.Rows.Take(2).Select(row => DisplayPath(row.LogicalPath, row.DefinitionKey)));
        return batch.Rows.Count <= 2 ? paths : L["HistoryDesign:MorePaths", paths, batch.Rows.Count - 2].Value;
    }

    private void ToggleExpanded(string id)
    {
        if (!ExpandedHistory.Add(id)) ExpandedHistory.Remove(id);
    }

    private bool HistorySensitive(ConfigurationValueHistory row) =>
        ConfigurationNodes.ContainsSensitiveValue(ConfigurationNodes.Resolve(ResolveDefinition(row.DefinitionKey)?.Root, row.LogicalPath));

    private string? HistoryValue(ConfigurationStoredValue? value) =>
        value?.Json == "null" ? L["Value:States:Null"] : ConfigurationDisplayValue.Scalar(value);

    private string DisplayPath(LogicalPath path, string? definitionKey) => path.Depth == 0 ? L["History:Workbench:Root"].Value
        : path.ToCanonicalString();

    private string AuditOperator(string? name, string? id) => !string.IsNullOrWhiteSpace(name)
        ? name : !string.IsNullOrWhiteSpace(id) ? id : L["History:Workbench:UnknownOperator"].Value;

    private string HistoryQuerySummary => _loadedHistoryRequest is null
        ? L["History:Workbench:QueryPending"].Value
        : string.Join(" · ", ScopeParts(_loadedHistoryRequest.DefinitionKey, _loadedHistoryRequest.From, _loadedHistoryRequest.To)
            .Concat(_loadedHistoryRequest.LogicalPath is null ? [] : new[] { DisplayPath(_loadedHistoryRequest.LogicalPath, _loadedHistoryRequest.DefinitionKey) }));

    private string GroupQuerySummary => _loadedGroupRequest is null
        ? L["History:Workbench:QueryPending"].Value
        : string.Join(" · ", ScopeParts(_loadedGroupRequest.DefinitionKey, _loadedGroupRequest.From, _loadedGroupRequest.To));

    private IEnumerable<string> ScopeParts(string? definitionKey, DateTimeOffset? from, DateTimeOffset? to)
    {
        yield return string.IsNullOrWhiteSpace(definitionKey) ? L["History:Workbench:AllDefinitions"].Value : DefinitionDisplay(definitionKey);
        yield return from is null && to is null ? L["History:Workbench:AllDates"].Value
            : L["History:Workbench:DateRange", from is { } start ? TimeDisplay.FormatDate(start) : L["History:Workbench:OpenStart"].Value,
                to is { } end ? TimeDisplay.FormatDate(end) : L["History:Workbench:OpenEnd"].Value].Value;
    }
}
