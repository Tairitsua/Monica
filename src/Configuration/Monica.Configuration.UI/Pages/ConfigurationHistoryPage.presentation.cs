using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.Pages;

public partial class ConfigurationHistoryPage
{
    private int _selectedTab;

    private void NavigateToGroupDefinition(string definitionKey) => NavigateToDefinition(definitionKey, null);


    private readonly HashSet<string> ExpandedHistory = new(StringComparer.Ordinal);
    private IEnumerable<ConfigurationHistoryDisplayRow> VisibleHistory
    {
        get
        {
            foreach (var row in _displayHistory)
            {
                yield return row;
                if (!row.IsCollapsed || !ExpandedHistory.Contains(row.Id)) continue;
                foreach (var detail in row.Rows.Skip(1))
                    yield return new(detail.HistoryId, detail.LogicalPath, [detail], false);
            }
        }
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
