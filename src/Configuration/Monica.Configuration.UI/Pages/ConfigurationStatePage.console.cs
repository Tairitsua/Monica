using Monica.Configuration.UI.Support;
using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Models;
using Monica.UI.Shared.Components.Visual;
using MudBlazor;

namespace Monica.Configuration.UI.Pages;

public partial class ConfigurationStatePage
{
    [SupplyParameterFromQuery(Name = "sheet")] private string? Sheet { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? Search { get; set; }
    [SupplyParameterFromQuery(Name = "lifecycle")] private string? Lifecycle { get; set; }
    [SupplyParameterFromQuery(Name = "dock")] private bool? ReviewDock { get; set; }
    [SupplyParameterFromQuery(Name = "review")] private string? ReviewMode { get; set; }
    [SupplyParameterFromQuery(Name = "revision")] private int? PublicationRevision { get; set; }

    private ConfigurationDefinitionPublicationTab PublicationTab => Sheet == "contributors"
        ? ConfigurationDefinitionPublicationTab.ReloadContributors : ConfigurationDefinitionPublicationTab.RevisionHistory;

    private void SelectPublicationTab(ConfigurationDefinitionPublicationTab tab) =>
        SetQuery("sheet", tab == ConfigurationDefinitionPublicationTab.ReloadContributors ? "contributors" : "publication");

    private void SelectPublicationRevision(int revision) =>
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameter("revision", revision), replace: true);

    private void ClosePublication() => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(
        new Dictionary<string, object?> { ["sheet"] = null, ["revision"] = null }), replace: true);
    private bool Docked => ReviewDock == true || ReviewMode == "docked";
    private bool _openingDefinitionSheet;
    private string? _selectionNotice;

    private void OpenDefinitionSheet(string sheet)
    {
        if (_selectedDefinition is null) return;
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
            { ["definitionKey"] = _selectedDefinition.DefinitionKey, ["sheet"] = sheet, ["revision"] = null }), replace: true);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed || _openingDefinitionSheet || _loadingDefinition || _selectedDefinition is null ||
            Sheet is not ("history" or "sources")) return;
        var sheet = Sheet;
        var selection = _selectionGeneration;
        _openingDefinitionSheet = true;
        try
        {
            await RunOwnedAsync((route, token) => sheet == "history"
                ? OpenSelectedDefinitionHistoryAsyncCore(route, token) : OpenDefinitionSourcesAsyncCore(route, token));
        }
        finally
        {
            _openingDefinitionSheet = false;
            if (!_disposed && selection == _selectionGeneration && Sheet == sheet) SetQuery("sheet", null);
            else if (!_disposed) StateHasChanged();
        }
    }
    [SupplyParameterFromQuery(Name = "values")] private bool? MatchValues { get; set; }
    private bool _loadedValueMode;
    private readonly Dictionary<string, IReadOnlyList<ConfigurationEffectiveValue>> _searchValues = new(StringComparer.OrdinalIgnoreCase);
    private string[] _restartKeys = [];
    private ConfigurationReloadStatusReport? _reloadReport;
    private IReadOnlySet<string> DriftedDefinitionKeys => (_reloadReport?.Definitions ?? [])
        .Where(d => d.HasVersionDrift).Select(d => d.DefinitionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string> RestartDefinitionKeys => _restartKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    private void AcceptReloadReport(ConfigurationReloadStatusReport? report) => _reloadReport = report;
    private Task UndoDocked(ConfigurationPendingReviewUndoRequest request) =>
        RunOwnedAsync((route, token) => UndoPendingReviewAsync(request, route, StateStore, StateStore.GetPending(), StateStore.GetValidationIssues()));
    private void ToggleDock() => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(
        new Dictionary<string, object?> { ["review"] = Docked ? null : "docked", ["dock"] = null }), replace: true);
    private void SetQuery(string key, string? value) => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameter(key, value), replace: true);

    private string SourceGateSummary => RuntimeValidationIssueCount > 0 ? L["Console:State:IssueCount", RuntimeValidationIssueCount] :
        _runtimeValidationReport?.IsValid == true ? L["Console:State:GateValid"] :
        _runtimeValidationReport?.Coverage == ConfigurationValidationCoverage.SchemaOnly ? L["Console:State:GateSchemaOnly"] : L["Validation:Unavailable"];
    private string OptionsGateSummary => OptionsValidationIssueCount > 0 ? L["Console:State:IssueCount", OptionsValidationIssueCount] :
        _optionsValidationError is not null ? L["Validation:Unavailable"] :
        UnobservedDefinitionKeys.Any() || _optionsValidationReports.Count == 0 ? L["Console:State:Unobserved", UnobservedDefinitionKeys.Count()] : L["Console:State:GateObservedOk"];

    private IReadOnlyList<ConfigurationValidationIssue> ConsoleIssues => StateStore.GetValidationIssues().Concat(RuntimeValidationIssues)
        .Concat(_optionsValidationReports.SelectMany(r => r.Issues.Select(i => ConfigurationValidationPresentation.FromRuntime(i, actualOptions: true))))
        .DistinctBy(i => (i.DefinitionKey, i.LogicalPath, i.ValidationError)).ToArray();
    private IReadOnlyDictionary<string, int> ConsoleIssueCounts => ConsoleIssues.GroupBy(i => i.DefinitionKey, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
    private sealed record AttentionReason(string Label, MoVisualRole Role, IReadOnlyList<string> Keys);
    private IReadOnlyList<AttentionReason> AttentionReasons =>
    [
        new("Console:State:Validation", MoVisualRole.Error, RuntimeValidationIssues.Select(i => i.DefinitionKey)
            .Concat(_optionsValidationReports.Where(r => r.Issues.Count > 0).Select(r => r.DefinitionKey))
            .Concat(StateStore.GetValidationIssues().Select(i => i.DefinitionKey)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
        new("Console:State:Faults", MoVisualRole.Error, _definitions.Where(d => !d.CanManage).Select(d => d.DefinitionKey).ToArray()),
        new("Console:State:Drift", MoVisualRole.Warning, _reloadReport?.Definitions.Where(d => d.HasVersionDrift).Select(d => d.DefinitionKey).ToArray() ?? []),
        new("Console:State:Restart", MoVisualRole.Warning, _restartKeys),
        new("Console:State:Drafts", MoVisualRole.Primary, PendingCountsByDefinition.Keys.ToArray())
    ];
    private IReadOnlySet<string> AttentionKeys => AttentionReasons.SelectMany(r => r.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
    internal static MoVisualRole VisualRole(Color color) => color switch
    {
        Color.Success => MoVisualRole.Success, Color.Error => MoVisualRole.Error, Color.Warning => MoVisualRole.Warning,
        Color.Primary => MoVisualRole.Primary, Color.Info => MoVisualRole.Info, _ => MoVisualRole.Neutral
    };
}
