using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Dialogs;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;
using MudBlazor;

namespace Monica.Configuration.UI.Pages;

/// <summary>Owns State-route reads, staged target edits, and native dialogs.</summary>
public partial class ConfigurationStatePage
{
    public const string PAGE_URL = ConfigurationUiRoutes.STATE_ROUTE;
    [SupplyParameterFromQuery(Name = "definitionKey")] public string? RouteDefinitionKey { get; set; }
    [SupplyParameterFromQuery(Name = "path")] public string? RoutePath { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? Search { get; set; }
    [SupplyParameterFromQuery(Name = "values")] private bool? MatchValues { get; set; }
    [SupplyParameterFromQuery(Name = "lifecycle")] private string? Lifecycle { get; set; }
    [SupplyParameterFromQuery(Name = "sheet")] private string? Sheet { get; set; }
    [SupplyParameterFromQuery(Name = "review")] private string? ReviewMode { get; set; }
    [SupplyParameterFromQuery(Name = "dock")] private bool? ReviewDock { get; set; }
    [SupplyParameterFromQuery(Name = "revision")] private int? PublicationRevision { get; set; }

    private readonly ConfigurationOperationLifetime _operations = new();
    private IReadOnlyList<ConfigurationDefinitionSummary> _definitions = [];
    private readonly Dictionary<string, ConfigurationDefinition> _details = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ConfigurationEffectiveValue>> _searchValues = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, IReadOnlyList<ConfigurationNodeSearchMatch>> _nodeMatches = new Dictionary<string, IReadOnlyList<ConfigurationNodeSearchMatch>>();
    private IReadOnlySet<string> _restartKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private ConfigurationDefinitionSummary? _selected;
    private ConfigurationDefinitionState? _state;
    private ConfigurationNodeDefinition? _section;
    private LogicalPath? _highlight;
    private ConfigurationValidationReport? _runtimeReport;
    private ConfigurationReloadStatusReport? _reloadReport;
    private ConfigurationMetadataStoreDiagnostic? _metadataDiagnostic;
    private ConfigurationDefinitionLifecycleFilter _lifecycle;
    private DateTimeOffset? _observedAt;
    private string? _catalogError, _selectionError, _validationError;
    private string _searchText = string.Empty;
    private bool _loadingCatalog, _loadingDefinition, _indexing, _dialogOpen, _catalogStarted;
    private bool? _indexedValues;
    private long _catalogGeneration, _selectionGeneration, _indexGeneration;
    private Task _render = Task.CompletedTask;

    private IReadOnlyList<PendingChange> Pending => StateStore.GetPending();
    private IReadOnlyList<ConfigurationValidationIssue> Issues => StateStore.GetValidationIssues().Concat(_runtimeReport?.Issues ?? []).ToArray();
    private bool CanEdit => _selected?.CanMutate == true && _state?.WriteTargetKind is not null && !_loadingDefinition;
    private bool Docked => ReviewMode == "docked" || ReviewDock == true;
    private IReadOnlyDictionary<string, int> PendingCounts => Pending.GroupBy(change => change.DefinitionKey, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, int> IssueCounts => Issues.Where(issue => issue.DefinitionKey is not null)
        .GroupBy(issue => issue.DefinitionKey!, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string> DriftedKeys => (_reloadReport?.Definitions ?? []).Where(definition => definition.HasVersionDrift)
        .Select(definition => definition.DefinitionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string> AttentionKeys => PendingCounts.Keys.Concat(IssueCounts.Keys).Concat(_restartKeys).Concat(DriftedKeys)
        .Concat(_definitions.Where(definition => !definition.CanManage).Select(definition => definition.DefinitionKey)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private string ValidationSummary => _runtimeReport is null ? L["Validation:Unavailable"]
        : _runtimeReport.IsValid ? L["Console:State:GateValid"] : L["Console:State:IssueCount", _runtimeReport.IssueCount];
    private IEnumerable<ConfigurationNodeDefinition> SectionNodes => _state is null ? []
        : ConfigurationNodes.Enumerate(_state.Definition.Root).Where(node => node.NodeKind == ConfigurationNodeKind.Object || !node.IsScalarCollection() && node.NodeKind != ConfigurationNodeKind.Scalar);
    private IEnumerable<ConfigurationNodeDefinition> VisibleNodes => _section is null ? []
        : _section.NodeKind != ConfigurationNodeKind.Object ? [_section]
        : ConfigurationNodes.Enumerate(_section).Where(node => node.RelativePath.Depth > 0 && (node.NodeKind != ConfigurationNodeKind.Object || node.Children.Count == 0));
    private ConfigurationDefinitionPublicationTab PublicationTab => Sheet == "contributors" ? ConfigurationDefinitionPublicationTab.ReloadContributors : ConfigurationDefinitionPublicationTab.RevisionHistory;

    protected override void OnInitialized() => StateStore.Changed += OnDraftsChanged;

    protected override async Task OnParametersSetAsync()
    {
        if (_operations.IsRetired) return;
        _searchText = Search ?? string.Empty;
        _lifecycle = Enum.TryParse<ConfigurationDefinitionLifecycleFilter>(Lifecycle, out var lifecycle)
            ? lifecycle : ConfigurationDefinitionLifecycleFilter.Active;
        RebuildMatches();
        if (!_catalogStarted)
        {
            _catalogStarted = true;
            await LoadCatalogAsync();
            return;
        }
        if (_observedAt is null) return;
        await RunAsync(_ => SynchronizeSelectionAsync());
        await RunAsync(_ => IndexAsync());
    }

    private Task LoadCatalogAsync() => RunAsync(async token =>
    {
        var generation = ++_catalogGeneration;
        ++_indexGeneration;
        _loadingCatalog = true;
        try
        {
            var result = await Facade.GetDefinitionCatalogAsync();
            if (_operations.IsRetired || generation != _catalogGeneration) return;
            if (result.IsFailure() || result.Data is null)
            {
                _catalogError = result.Message ?? L["Common:Errors:LoadFailed"];
                return;
            }
            _definitions = result.Data.Definitions;
            _metadataDiagnostic = result.Data.StoreDiagnostic;
            _observedAt = DateTimeOffset.UtcNow;
            _catalogError = null;
            _details.Clear();
            _searchValues.Clear();
            _indexedValues = null;
            _indexing = false;

            var selection = SynchronizeSelectionAsync(refresh: true);
            var validation = LoadValidationAsync(token);
            var startup = Task.WhenAll(_definitions.Where(definition => definition.Kind == ConfigurationKind.Startup && definition.CanManage)
                .Select(async definition => (definition.DefinitionKey, State: (await Facade.GetDefinitionStateAsync(definition.DefinitionKey)).Data)));
            await Task.WhenAll(selection, validation, startup);
            if (_operations.IsRetired || generation != _catalogGeneration) return;
            _restartKeys = startup.Result.Where(item => item.State?.StartupCandidate?.RequiresRestart == true)
                .Select(item => item.DefinitionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            await IndexAsync();
        }
        finally { if (!_operations.IsRetired && generation == _catalogGeneration) _loadingCatalog = false; }
    });

    private async Task SynchronizeSelectionAsync(bool refresh = false)
    {
        var summary = RouteDefinitionKey is { Length: > 0 } key
            ? _definitions.FirstOrDefault(definition => ConfigurationNodes.SameDefinition(definition.DefinitionKey, key))
            : _definitions.FirstOrDefault(definition => definition.CanMutate && _lifecycle.Includes(definition.LifecycleState))
                ?? _definitions.FirstOrDefault(definition => definition.CanManage && _lifecycle.Includes(definition.LifecycleState));

        if (summary is not null && !_lifecycle.Includes(summary.LifecycleState)) _lifecycle = ConfigurationDefinitionLifecycleFilter.All;
        if (!refresh && ConfigurationNodes.SameDefinition(_selected?.DefinitionKey, summary?.DefinitionKey) && (_state is not null || _loadingDefinition))
        {
            ApplyRoutePath();
            return;
        }

        var generation = ++_selectionGeneration;
        _selected = summary;
        _state = null;
        _section = null;
        _highlight = null;
        _selectionError = summary is null && RouteDefinitionKey is { Length: > 0 } requested
            ? L["State:Definitions:RequestedDefinitionNotFound", requested].Value : null;
        _loadingDefinition = summary?.CanManage == true;
        if (!_loadingDefinition) return;

        try
        {
            var result = await Facade.GetDefinitionStateAsync(summary!.DefinitionKey);
            if (_operations.IsRetired || generation != _selectionGeneration) return;
            if (result.IsFailure() || result.Data is null)
            {
                _selectionError = result.Message ?? L["Common:Errors:LoadFailed"];
                return;
            }
            _state = result.Data;
            _details[_state.Definition.DefinitionKey] = _state.Definition;
            _searchValues[_state.Definition.DefinitionKey] = _state.EffectiveValues;
            ApplyRoutePath();
            RebuildMatches();
        }
        finally { if (!_operations.IsRetired && generation == _selectionGeneration) _loadingDefinition = false; }
    }

    private void ApplyRoutePath()
    {
        if (_state is null) return;
        var root = _state.Definition.Root;
        LogicalPath path;
        try { path = string.IsNullOrWhiteSpace(RoutePath) ? LogicalPath.Root : LogicalPath.Parse(RoutePath); }
        catch (FormatException) { path = LogicalPath.Root; }
        _section = ConfigurationNodes.Enumerate(root).Where(node => ConfigurationNodes.Contains(node.RelativePath, path))
            .OrderByDescending(node => node.RelativePath.Depth).FirstOrDefault() ?? root;
        _highlight = path.Depth > 0 ? path : null;
    }

    private async Task LoadValidationAsync(CancellationToken token)
    {
        var result = await Facade.GetRuntimeValidationReportAsync(token);
        if (_operations.IsRetired) return;
        _runtimeReport = result.Data;
        _validationError = result.IsFailure() ? result.Message : null;
    }

    private Task ReloadSelectionAsync() => RunAsync(async token =>
    {
        await SynchronizeSelectionAsync(refresh: true);
        await LoadValidationAsync(token);
    });

    private async Task IndexAsync()
    {
        if (_searchText.Length == 0 || _indexing && _indexedValues == MatchValues) return;
        var includeValues = MatchValues == true;
        var generation = ++_indexGeneration;
        _indexedValues = MatchValues;
        _indexing = true;
        try
        {
            foreach (var summary in _definitions.Where(definition => definition.CanManage))
            {
                if (_operations.IsRetired || generation != _indexGeneration) return;
                if (_details.ContainsKey(summary.DefinitionKey) && (!includeValues || _searchValues.ContainsKey(summary.DefinitionKey))) continue;
                if (includeValues)
                {
                    var result = await Facade.GetDefinitionStateAsync(summary.DefinitionKey);
                    if (_operations.IsRetired || generation != _indexGeneration) return;
                    if (result.Data is { } state) { _details[summary.DefinitionKey] = state.Definition; _searchValues[summary.DefinitionKey] = state.EffectiveValues; }
                }
                else
                {
                    var result = await Facade.GetDefinitionAsync(summary.DefinitionKey);
                    if (_operations.IsRetired || generation != _indexGeneration) return;
                    if (result.Data is { } detail) _details[summary.DefinitionKey] = detail.Definition;
                }
                RebuildMatches();
                await InvokeAsync(StateHasChanged);
            }
        }
        finally { if (!_operations.IsRetired && generation == _indexGeneration) _indexing = false; }
    }

    private void RebuildMatches()
    {
        var terms = ConfigurationCatalogSearch.Tokenize(_searchText);
        _nodeMatches = _details.Values.Select(definition => (definition.DefinitionKey,
                Matches: ConfigurationCatalogSearch.FindNodeMatches(definition, terms, MatchValues == true ? _searchValues.GetValueOrDefault(definition.DefinitionKey) : null)))
            .Where(item => item.Matches.Count > 0).ToDictionary(item => item.DefinitionKey, item => item.Matches, StringComparer.OrdinalIgnoreCase);
    }

    private Task SearchAsync(string search) { _searchText = search; SetQuery("q", string.IsNullOrEmpty(search) ? null : search); return Task.CompletedTask; }
    private Task ChangeLifecycleAsync(ConfigurationDefinitionLifecycleFilter filter)
    {
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
        { ["lifecycle"] = filter.ToString(), ["definitionKey"] = null, ["path"] = null }), replace: true);
        return Task.CompletedTask;
    }
    private Task SelectDefinitionAsync(ConfigurationDefinitionSummary definition) => NavigateTo(definition.DefinitionKey, null);
    private Task SelectPathAsync(LogicalPath path) => NavigateTo(_selected?.DefinitionKey, path);
    private Task SelectMatchAsync(ConfigurationNodeSearchMatch match) => NavigateTo(match.DefinitionKey, match.Node.RelativePath);
    private Task JumpIssueAsync(ConfigurationValidationIssue issue) => NavigateTo(issue.DefinitionKey, issue.LogicalPath);
    private Task JumpChangeAsync(PendingChange change) => NavigateTo(change.DefinitionKey, change.LogicalPath);
    private Task NavigateTo(string? definition, LogicalPath? path)
    {
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
        { ["definitionKey"] = definition, ["path"] = path is { Depth: > 0 } ? path.ToCanonicalString() : null, ["sheet"] = null }));
        return Task.CompletedTask;
    }

    private void ToggleDock() => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(
        new Dictionary<string, object?> { ["review"] = Docked ? null : "docked", ["dock"] = null }), replace: true);
    private void SetQuery(string key, string? value) => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameter(key, value), replace: true);
    private void SelectPublicationTab(ConfigurationDefinitionPublicationTab tab) => SetQuery("sheet", tab == ConfigurationDefinitionPublicationTab.ReloadContributors ? "contributors" : "publication");
    private void SelectPublicationRevision(int revision) => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameter("revision", revision), replace: true);
    private void ClosePublication() => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
        { ["sheet"] = null, ["revision"] = null }), replace: true);
    private void AcceptReloadReport(ConfigurationReloadStatusReport? report) => _reloadReport = report;

    private Task ReviewAsync() => RunDialogAsync(async () =>
    {
        var submitted = Pending.ToArray();
        var parameters = new DialogParameters<SaveMutationGroupDialog>
        {
            { dialog => dialog.Changes, submitted }, { dialog => dialog.ValidationIssues, StateStore.GetValidationIssues() },
            { dialog => dialog.AllowDock, !Docked },
            { dialog => dialog.Applied, EventCallback.Factory.Create<ConfigurationMutationGroupApplyResult>(StateStore, result => StateStore.AcceptApplied(submitted, result)) }
        };
        var result = await ShowAsync<SaveMutationGroupDialog>(L["Dialogs:SaveGroup:Title"], parameters);
        if (_operations.IsRetired || result is not { Canceled: false, Data: SaveMutationGroupDialogResult review }) return;
        if (review.ApplyResult is { } applied)
        {
            StateStore.AcceptApplied(submitted, applied);
            ConfigurationMutationFeedback.Show(applied, Snackbar, L);
            await ReloadSelectionAsync();
        }
        else if (review.ReloadRequested)
        {
            foreach (var draft in submitted)
                if (ReferenceEquals(draft, StateStore.Get(draft.DefinitionKey, draft.LogicalPath))) StateStore.Undo(draft.DefinitionKey, draft.LogicalPath);
            await ReloadSelectionAsync();
        }
        else if (review.DockReviewRequested) ToggleDock();
        else if (review.JumpTarget is { } issue) await JumpIssueAsync(issue);
        else if (review.JumpChangeTarget is { } change) await JumpChangeAsync(change);
    });

    private Task EditRootJsonAsync() => RunDialogAsync(async () =>
    {
        if (!CanEdit || _state is not { } state) return;
        var parameters = new DialogParameters<ConfigurationJsonEditDialog>
        {
            { dialog => dialog.DefinitionState, state }, { dialog => dialog.Node, state.Definition.Root },
            { dialog => dialog.PendingChanges, StateStore.GetScope(state.Definition.DefinitionKey, LogicalPath.Root) }
        };
        var result = await ShowAsync<ConfigurationJsonEditDialog>(L["ImportExport:JsonEditor:Title"], parameters, ConfigurationJsonEditDialog.Options);
        if (!_operations.IsRetired && result is { Canceled: false, Data: ConfigurationJsonDraftResult draft })
            StateStore.ReplaceScope(draft.DefinitionKey, draft.ScopePath, draft.Changes, draft.ValidationIssues);
    });

    private Task OpenImportAsync() => RunDialogAsync(async () =>
    {
        var result = await ShowAsync<ConfigurationImportDialog>(L["ImportExport:Import:Title"], new DialogParameters<ConfigurationImportDialog>());
        if (_operations.IsRetired || result is not { Canceled: false, Data: ConfigurationImportReport report }) return;
        var count = report.Drafts.Sum(StateStore.MergeImportDraft);
        Snackbar.Add(L["ImportExport:Import:Staged", count, report.ValidationIssues.Count], Severity.Success);
        if (count < report.Changes.Count)
            Snackbar.Add(L["ImportExport:Import:AncestorDraftConflict", report.Changes.Count - count], Severity.Warning);
    });

    private Task OpenExportAsync(string? key, string? name) => RunDialogAsync(async () =>
    {
        await ShowAsync<ConfigurationExportDialog>(L["Common:Actions:Export"], new()
        { { dialog => dialog.DefinitionKey, key }, { dialog => dialog.DefinitionDisplayName, name } });
    });

    private Task OpenSelectedPurgeAsync() => _selected is { } summary ? OpenPurgeAsync(summary) : Task.CompletedTask;
    private Task OpenPurgeAsync(ConfigurationDefinitionSummary summary) => RunDialogAsync(async () =>
    {
        var preview = await Facade.PreviewDefinitionPurgeAsync(summary.DefinitionKey);
        if (_operations.IsRetired) return;
        if (preview.IsFailure() || preview.Data is null) { Snackbar.Add(preview.Message ?? L["Common:Errors:LoadFailed"], Severity.Error); return; }
        var result = await ShowAsync<ConfigurationDefinitionPurgeDialog>(L["DefinitionPurge:Title", preview.Data.DisplayName], new() { { dialog => dialog.Preview, preview.Data } });
        if (_operations.IsRetired || result is not { Canceled: false, Data: ConfigurationDefinitionPurgeRequest request }) return;
        var applied = await Facade.PurgeDefinitionAsync(request);
        if (applied.IsSuccess()) StateStore.UndoScope(request.DefinitionKey, LogicalPath.Root);
        if (_operations.IsRetired) return;
        if (applied.IsFailure()) Snackbar.Add(applied.Message ?? L["Common:Errors:LoadFailed"], Severity.Error);
        else { Snackbar.Add(L["DefinitionPurge:Messages:Succeeded", preview.Data.DisplayName], Severity.Success); ClosePublication(); await LoadCatalogAsync(); }
    });

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_operations.IsRetired || _dialogOpen || _state is not { } state || Sheet is not ("history" or "sources")) return;
        var sheet = Sheet;
        await RunDialogAsync(async () =>
        {
            if (sheet == "sources")
                await ShowAsync<ConfigurationDefinitionSourcesDialog>(L["Sources:Definition:Title"], new() { { dialog => dialog.Definition, state.Definition } });
            else
            {
                var request = new ConfigurationHistoryPageRequest { DefinitionKey = state.Definition.DefinitionKey };
                var page = await Facade.QueryHistoryPageAsync(request);
                if (_operations.IsRetired) return;
                if (page.IsFailure() || page.Data is null) { Snackbar.Add(page.Message ?? L["Common:Errors:LoadFailed"], Severity.Error); return; }
                var result = await ShowAsync<ConfigurationHistoryDiffDialog>(L["History:Dialog:Title"], new()
                {
                    { dialog => dialog.HistoryRequest, request }, { dialog => dialog.InitialPage, page.Data },
                    { dialog => dialog.Definition, state.Definition }, { dialog => dialog.AllowRollback, _selected?.CanMutate == true }
                });
                if (!_operations.IsRetired && result is { Canceled: false, Data: ConfigurationMutationGroupApplyResult applied })
                { ConfigurationMutationFeedback.Show(applied, Snackbar, L); await ReloadSelectionAsync(); }
            }
        });
        if (!_operations.IsRetired && Sheet == sheet) SetQuery("sheet", null);
    }

    private Task<DialogResult?> ShowAsync<T>(string title, DialogParameters<T> parameters, DialogOptions? options = null) where T : ComponentBase =>
        _operations.ShowDialogAsync(() => DialogService.ShowAsync<T>(title, parameters, options ?? new() { MaxWidth = MaxWidth.ExtraLarge, FullWidth = true, CloseOnEscapeKey = true }));

    private async Task RunDialogAsync(Func<Task> action)
    {
        if (_dialogOpen || _operations.IsRetired) return;
        _dialogOpen = true;
        try { await RunAsync(_ => action()); }
        finally { if (!_operations.IsRetired) _dialogOpen = false; }
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_operations.IsRetired) return;
        try { await _operations.RunAsync(action); }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    private Task RefreshDraftsAsync() => Task.CompletedTask;
    private Task UndoAsync(ConfigurationPendingReviewUndoRequest request) { request.ApplyTo(StateStore); return Task.CompletedTask; }
    private Task UndoAllAsync() { StateStore.Clear(); return Task.CompletedTask; }
    private void OnDraftsChanged()
    {
        if (!_operations.IsRetired) _render = InvokeAsync(() => { if (!_operations.IsRetired) StateHasChanged(); });
    }

    public ValueTask DisposeAsync()
    {
        StateStore.Changed -= OnDraftsChanged;
        return _operations.RetireAsync(async () => await _render);
    }
}
