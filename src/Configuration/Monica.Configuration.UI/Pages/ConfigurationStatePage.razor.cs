using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Components;
using Monica.Configuration.UI.Dialogs;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Configuration.Utils;
using Monica.Core.Results;
using Monica.Tool.Extensions;
using Monica.UI.Icons;
using MudBlazor;

namespace Monica.Configuration.UI.Pages;

/// <summary>Owns the configuration State route, its borrowed drafts, reads, and native dialog operations.</summary>
public partial class ConfigurationStatePage
{
    /// <summary>Gets the Configuration State workspace route.</summary>
    public const string PAGE_URL = ConfigurationUiRoutes.STATE_ROUTE;
    private const int SOURCE_VALIDATION_PANEL = 0;
    private const int OPTIONS_VALIDATION_PANEL = 1;

    private readonly List<ConfigurationDefinitionSummary> _definitions = [];
    private readonly Dictionary<string, ConfigurationDefinition> _definitionDetails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<LogicalPath, ConfigurationEffectiveValue> _effectiveValues = [];
    private readonly Dictionary<LogicalPath, ConfigurationSourceDescriptor> _externalEffectiveSources = [];
    private ConfigurationDefinitionSummary? _selectedSummary;
    private ConfigurationDefinition? _selectedDefinition;
    private ConfigurationEditableScopeSnapshot? _selectedEditableScope;
    private bool _editableScopeNeedsReload;
    private long? _selectedStoreVersion;
    private ConfigurationStartupCandidate? _startupCandidate;
    private Monica.Configuration.Models.ConfigurationStartupStatus? _startupStatus;
    private bool _isUnpersisted;
    private ConfigurationNodeDefinition? _selectedNode;
    private string _searchText = string.Empty;
    private ConfigurationDefinitionLifecycleFilter _lifecycleFilter = ConfigurationDefinitionLifecycleFilter.Active;
    private DateTimeOffset? _catalogObservedAt;
    private string? _catalogReadFailure;
    private bool _catalogLoaded;
    private bool _loadingDefinitions = true;
    private bool _loadingDefinition;
    private int _pendingCount;
    private int _validationIssueCount;
    private LogicalPath? _highlightedPath;
    private LogicalPath? _highlightedRowPath;
    private ConfigurationValidationReport? _runtimeValidationReport;
    private IReadOnlyList<ConfigurationOptionsValidationReport> _optionsValidationReports = [];
    private string? _runtimeValidationError;
    private string? _optionsValidationError;
    private bool _validationLoading;
    private long _validationGeneration;
    private readonly CancellationTokenSource _validationLifetime = new();
    private CancellationTokenSource? _validationCancellation;
    private bool _runtimeValidationPopoverOpen;
    private int _validationPanelIndex;
    private ConfigurationReloadStatusButton? _reloadStatusButton;
    private ConfigurationMetadataStoreDiagnostic? _metadataStoreDiagnostic;
    private bool _definitionCatalogHealthy;
    private bool _disposed;
    private Task _pendingStateRender = Task.CompletedTask;
    private readonly object _retirementGate = new();
    private readonly ConfigurationOperationLifetime _routeLifetime = new();
    private (string? DefinitionKey, string? Path)? _routeIdentity;
    private CancellationTokenSource? _selectionCancellation;
    private CancellationTokenSource? _searchDebounceCancellation;
    private CancellationTokenSource? _searchIndexCancellation;
    private readonly SemaphoreSlim _searchIndexSlots = new(6);
    private string? _observedSearch;
    private string? _observedLifecycle;
    private IReadOnlyList<string> _searchTerms = [];
    private IReadOnlyDictionary<string, IReadOnlyList<ConfigurationNodeSearchMatch>> _nodeSearchMatches =
        new Dictionary<string, IReadOnlyList<ConfigurationNodeSearchMatch>>(StringComparer.OrdinalIgnoreCase);
    private bool _indexingSearch;
    private int _indexedDefinitionCount;
    private int _totalIndexableDefinitions;
    private TaskCompletionSource? _retirement;
    private long _catalogGeneration;
    private long _selectionGeneration;
    private long _valueReadGeneration;

    /// <summary>Gets the exact definition identity supplied by State-route navigation.</summary>
    [SupplyParameterFromQuery(Name = "definitionKey")]
    public string? RouteDefinitionKey { get; set; }

    /// <summary>Gets the logical path query text, parsed through the existing configuration route contract.</summary>
    [SupplyParameterFromQuery(Name = "path")]
    public string? RoutePath { get; set; }

    private bool CanInspectSelectedDefinitionSources =>
        _selectedDefinition?.Origin == ConfigurationDefinitionOrigin.LocalScan;

    private bool CanMutateSelectedDefinition =>
        !_loadingDefinition && !_editableScopeNeedsReload && _definitionCatalogHealthy && _selectedSummary?.CanMutate is true;

    private bool IsSelectedDefinitionRetired =>
        _selectedSummary?.LifecycleState == ConfigurationDefinitionLifecycleState.Retired;

    private bool HasSelectedDefinitionDriftedDrafts =>
        _selectedDefinition is not null
        && StateStore.GetScope(_selectedDefinition.DefinitionKey, LogicalPath.Root)
            .Any(static change => change.IsBaselineDrifted);

    private Task DiscardSelectedDefinitionStaleDraftsAsync() =>
        RunOwnedAsync(async (route, token) =>
        {
            if (_selectedDefinition is null) return;
            StateStore.UndoScope(_selectedDefinition.DefinitionKey, LogicalPath.Root);
            await RefreshPendingCount();
            await ReloadSelectedEffectiveValuesAndValidationAsyncCore(route, token);
        });

    private bool CanUseCatalogOperations => !_loadingDefinitions && _definitionCatalogHealthy;

    private bool CanSavePendingGroup
    {
        get
        {
            var affectedDefinitionKeys = StateStore.GetPending()
                .Select(static change => change.DefinitionKey)
                .Concat(StateStore.GetValidationIssues().Select(static issue => issue.DefinitionKey))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            return affectedDefinitionKeys.All(definitionKey => _definitions.Any(definition =>
                definition.CanMutate
                && string.Equals(definition.DefinitionKey, definitionKey, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private string CatalogOperationTooltip(string actionKey)
    {
        return CanUseCatalogOperations
            ? L[actionKey].Value
            : L["State:Definitions:CatalogOperationBlocked"].Value;
    }

    private string ReloadBehaviorLabel(ConfigurationReloadBehavior behavior)
    {
        return ConfigurationReloadBehaviorFormatter.Label(behavior, L);
    }

    private static Color ReloadBehaviorColor(ConfigurationReloadBehavior behavior)
    {
        return behavior.RequiresProcessRestart() ? Color.Warning : Color.Info;
    }

    private IReadOnlyList<string> SearchTerms => _searchTerms;

    private IReadOnlyDictionary<string, int> PendingCountsByDefinition =>
        StateStore.GetPending()
            .GroupBy(change => change.DefinitionKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<string, int> RuntimeValidationCountsByDefinition =>
        _runtimeValidationReport?.Issues
            .GroupBy(issue => issue.DefinitionKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
        ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    private int RuntimeValidationIssueCount => _runtimeValidationReport?.IssueCount ?? 0;

    private Color RuntimeValidationStatusColor =>
        _validationLoading ? Color.Info : _runtimeValidationReport is null
            ? Color.Warning
            : ConfigurationValidationPresentation.StatusColor(_runtimeValidationReport.Coverage, _runtimeValidationReport.IsValid);

    private string RuntimeValidationStatusIcon =>
        _validationLoading ? MoIcons.Hourglass : _runtimeValidationReport is null
            ? MoIcons.Help
            : _runtimeValidationReport.IsValid
                ? MoIcons.Success
                : MoIcons.Warning;

    private string RuntimeValidationStatusTooltip =>
        $"{L["Validation:SourceTitle"]}: {RuntimeValidationSummary}";

    private string RuntimeValidationSummary =>
        _validationLoading ? L["Validation:Pending"].Value : _runtimeValidationReport is null
            ? L["State:RuntimeValidation:Unavailable"].Value
            : _runtimeValidationReport.Coverage switch
            {
                ConfigurationValidationCoverage.Failed => L["Validation:FailedSummary"].Value,
                ConfigurationValidationCoverage.SchemaOnly => L["Validation:SchemaOnlySummary"].Value,
                _ => _runtimeValidationReport.IsValid
                    ? L["State:RuntimeValidation:ValidSummary"].Value
                    : L["State:RuntimeValidation:InvalidSummary", RuntimeValidationIssueCount, RuntimeValidationCountsByDefinition.Count].Value
            };

    private IReadOnlyList<ConfigurationValidationIssue> RuntimeValidationIssues =>
        _runtimeValidationReport?.Issues.Select(ToUiValidationIssue).ToArray() ?? [];

    private int OptionsValidationIssueCount => _optionsValidationReports.Sum(report => report.Issues.Count);

    private Color OptionsValidationStatusColor => _validationLoading ? Color.Info
        : _optionsValidationError is not null ? Color.Error
        : _optionsValidationReports.Any(report => report.Coverage == ConfigurationValidationCoverage.Failed) ? Color.Error
        : _optionsValidationReports.Any(report => report.Coverage == ConfigurationValidationCoverage.SchemaOnly) ? Color.Warning
        : _optionsValidationReports.Any(report => !report.IsValid) ? Color.Error
        : _optionsValidationReports.Count == 0 || UnobservedDefinitionKeys.Any() ? Color.Default
        : _optionsValidationReports.All(report => report.IsValid) ? Color.Success : Color.Error;

    private string OptionsValidationStatusIcon => _validationLoading ? MoIcons.Hourglass
        : _optionsValidationError is not null ? MoIcons.Warning
        : _optionsValidationReports.Any(report => !report.IsValid) ? MoIcons.Warning
        : _optionsValidationReports.Count == 0 || UnobservedDefinitionKeys.Any() ? MoIcons.EyeOff
        : _optionsValidationReports.All(report => report.IsValid) ? MoIcons.Success : MoIcons.Warning;

    private string OptionsValidationSummary =>
        _validationLoading ? L["Validation:Pending"].Value
        : _optionsValidationError is not null ? L["Validation:Unavailable"].Value
        : _optionsValidationReports.Any(report => report.Coverage == ConfigurationValidationCoverage.Failed) ? L["Validation:FailedSummary"].Value
        : _optionsValidationReports.Any(report => report.Coverage == ConfigurationValidationCoverage.SchemaOnly) ? L["Validation:SchemaOnlySummary"].Value
        : _optionsValidationReports.Any(report => !report.IsValid) ? L["Validation:Invalid"].Value
        : _optionsValidationReports.Count == 0 || UnobservedDefinitionKeys.Any() ? L["Validation:NoObserved"].Value
        : _optionsValidationReports.All(report => report.IsValid) ? L["Validation:Valid"].Value : L["Validation:Invalid"].Value;

    private string OptionsValidationTooltip => $"{L["Validation:OptionsTitle"]}: {OptionsValidationSummary}";

    private IEnumerable<string> UnobservedDefinitionKeys =>
        _definitions.Select(definition => definition.DefinitionKey)
            .Union((_runtimeValidationReport?.DefinitionReports ?? []).Select(report => report.DefinitionKey),
                StringComparer.OrdinalIgnoreCase)
            .Except(_optionsValidationReports.Select(report => report.DefinitionKey), StringComparer.OrdinalIgnoreCase);

    private string ValidationDefinitionName(string definitionKey) =>
        _definitions.FirstOrDefault(definition => string.Equals(definition.DefinitionKey, definitionKey, StringComparison.OrdinalIgnoreCase))?.DisplayName
        ?? definitionKey;

    private IReadOnlyList<ConfigurationSectionItem> SectionItems =>
        _selectedDefinition is null
            ? []
            : EnumerateSectionNodes(_selectedDefinition.Root)
                .Select(BuildSectionItem)
                .ToArray();

    private IEnumerable<ConfigurationNodeDefinition> VisibleNodes
    {
        get
        {
            if (_selectedNode is null)
            {
                return [];
            }

            if (IsSimpleEditableNode(_selectedNode))
            {
                return [_selectedNode];
            }

            var nodes = EnumerateNodes(_selectedNode).Where(node => node.RelativePath.Depth > 0 &&
                (node.NodeKind != ConfigurationNodeKind.Object || node.Children.Count == 0 || node == _selectedNode)).ToArray();
            return nodes.Length == 0 ? [_selectedNode] : nodes;
        }
    }

    protected override Task OnInitializedAsync()
    {
        StateStore.Changed += OnStateStoreChanged;
        return RefreshPendingCount();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_disposed) return;
        _runtimeValidationPopoverOpen = Sheet is "validation" or "options";
        _validationPanelIndex = Sheet == "options" ? OPTIONS_VALIDATION_PANEL : SOURCE_VALIDATION_PANEL;
        var searchChanged = _observedSearch != Search;
        var valueModeChanged = _loadedValueMode != (MatchValues == true);
        var lifecycleChanged = _observedLifecycle != Lifecycle;
        if (searchChanged)
        {
            _observedSearch = Search;
            _searchDebounceCancellation?.Cancel();
            _searchText = Search ?? string.Empty;
        }
        _loadedValueMode = MatchValues == true;
        if (lifecycleChanged)
        {
            _observedLifecycle = Lifecycle;
            _lifecycleFilter = Enum.TryParse<ConfigurationDefinitionLifecycleFilter>(Lifecycle, out var filter)
                ? filter : ConfigurationDefinitionLifecycleFilter.Active;
        }

        var targetChanged = _routeIdentity != (RouteDefinitionKey, RoutePath);
        _routeIdentity = (RouteDefinitionKey, RoutePath);
        var indexChanged = searchChanged || valueModeChanged || lifecycleChanged;
        if (indexChanged) ResetSearchIndex();

        if (!_catalogLoaded)
        {
            // A pending initial catalog read resolves the latest target when it completes.
            if (_catalogGeneration == 0) await LoadDefinitionsAsync();
            return;
        }

        if (targetChanged || lifecycleChanged)
        {
            var previousFilter = _lifecycleFilter;
            await RunOwnedAsync((route, token) => SynchronizeRouteTargetAsyncCore(route, token));
            indexChanged |= previousFilter != _lifecycleFilter;
        }
        if (indexChanged && !_disposed)
            await RunOwnedAsync(EnsureDefinitionDetailsAsyncCore);
    }

    /// <summary>Rejects new route work, closes owned dialogs, and joins actual reads and admitted persistence.</summary>
    /// <remarks>The circuit-scoped draft store is borrowed and remains alive after this route retires.</remarks>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        lock (_retirementGate)
        {
            if (_retirement is not null) return new(_retirement.Task);
            _disposed = true;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion;
        }

        StateStore.Changed -= OnStateStoreChanged;
        _ = CompleteRetirementAsync(completion);
        return new(completion.Task);
    }

    private async Task CompleteRetirementAsync(TaskCompletionSource completion)
    {
        _selectionCancellation?.Cancel();
        _searchDebounceCancellation?.Cancel();
        _searchIndexCancellation?.Cancel();
        var failures = new List<Exception>();
        try { await _routeLifetime.RetireAsync(); }
        catch (Exception exception) { failures.Add(exception); }
        try { await _pendingStateRender; }
        catch (Exception exception) { failures.Add(exception); }
        try { _validationLifetime.Dispose(); }
        catch (Exception exception) { failures.Add(exception); }
        _searchIndexSlots.Dispose();
        if (failures.Count == 0) completion.TrySetResult();
        else completion.TrySetException(new AggregateException("Configuration State retirement failed.", failures));
    }

    private async Task RunOwnedAsync(Func<ConfigurationOperationLifetime, CancellationToken, Task> operation)
    {
        var route = _routeLifetime;
        if (_disposed || route.IsRetired) return;
        try { await route.RunAsync(token => operation(route, token)); }
        catch (OperationCanceledException) when (route.IsRetired) { }
    }

    private Task<T> RunOwnedAsync<T>(Func<ConfigurationOperationLifetime, CancellationToken, Task<T>> operation)
    {
        var route = _routeLifetime;
        return route.RunAsync(token => operation(route, token));
    }

    private Task LoadDefinitionsAsync() =>
        RunOwnedAsync((route, token) => LoadDefinitionsAsyncCore(route, token));

    private async Task LoadDefinitionsAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var generation = ++_catalogGeneration;
        _loadingDefinitions = true;
        _definitionCatalogHealthy = false;
        _searchIndexCancellation?.Cancel();
        _indexingSearch = false;
        var result = await Facade.GetDefinitionCatalogAsync();
        if (route.IsRetired || generation != _catalogGeneration)
        {
            return;
        }

        var error = result;
        var catalog = result.Data;
        if (result.IsFailure() || catalog is null)
        {
            Snackbar.Add($"{L["Common:Errors:LoadFailed"]}: {error.Message}", Severity.Error);
            _catalogReadFailure = error.Message ?? L["Common:Errors:LoadFailed"];
            if (_catalogObservedAt.HasValue) { _loadingDefinitions = false; return; }
            _definitions.Clear();
            _metadataStoreDiagnostic = null;
            _runtimeValidationReport = null;
            ++_validationGeneration;
            _validationCancellation?.Cancel();
            _validationLoading = false;
            _optionsValidationReports = [];
            _optionsValidationError = L["Validation:Unavailable"].Value;
            ClearSelectedDefinition();
            _loadingDefinitions = false;
            return;
        }

        _definitions.Clear();
        _definitions.AddRange(catalog.Definitions);
        _catalogLoaded = true;
        _catalogReadFailure = null;
        _catalogObservedAt = DateTimeOffset.UtcNow;
        _metadataStoreDiagnostic = catalog.StoreDiagnostic;
        _definitionCatalogHealthy = catalog.IsHealthy;
        _searchIndexCancellation?.Cancel();
        _definitionDetails.Clear();
        _searchValues.Clear();
        ResetSearchIndex();
        var selection = SynchronizeRouteTargetAsyncCore(route, token, refresh: true);
        await InvokeAsync(StateHasChanged);

        // Startup candidates and validation are catalog observations, never selection work.
        var startup = Task.WhenAll(catalog.Definitions.Where(d => d.Kind == ConfigurationKind.Startup && d.CanManage)
            .Select(async d => (d.DefinitionKey, (await Facade.GetDefinitionStateAsync(d.DefinitionKey)).Data?.StartupCandidate)));
        var validation = LoadRuntimeValidationReportAsyncCore(route, token);
        await Task.WhenAll(selection, startup, validation);
        if (route.IsRetired || generation != _catalogGeneration) return;
        _restartKeys = startup.Result.Where(d => d.StartupCandidate?.RequiresRestart == true).Select(d => d.DefinitionKey).ToArray();
        if (StateStore.GetPending().Count > 0)
        {
            await RefreshPendingChangeBaselinesAsyncCore(route, token);
        }
        if (route.IsRetired || generation != _catalogGeneration) return;
        _loadingDefinitions = false;
        await EnsureDefinitionDetailsAsyncCore(route, token);
    }

    private void ClearSelectedDefinition()
    {
        _selectionCancellation?.Cancel();
        ++_selectionGeneration;
        ++_valueReadGeneration;
        _loadingDefinition = false;
        _selectedSummary = null;
        ResetSelectedDefinitionState();
    }

    private void ResetSelectedDefinitionState()
    {
        _selectedDefinition = null;
        ClearEditableScope();
        _selectedStoreVersion = null;
        _startupCandidate = null;
        _startupStatus = null;
        _isUnpersisted = false;
        _selectedNode = null;
        _highlightedPath = null;
        _highlightedRowPath = null;
        _effectiveValues.Clear();
        _externalEffectiveSources.Clear();
    }

    private Task LoadRuntimeValidationReportAsync() =>
        RunOwnedAsync((route, token) => LoadRuntimeValidationReportAsyncCore(route, token));

    private async Task LoadRuntimeValidationReportAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (route.IsRetired)
        {
            return;
        }

        var generation = ++_validationGeneration;
        _validationCancellation?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, _validationLifetime.Token);
        var validationToken = cancellation.Token;
        _validationCancellation = cancellation;
        _validationLoading = true;
        _runtimeValidationError = null;
        _optionsValidationError = null;
        try
        {
            var sourceTask = Facade.GetRuntimeValidationReportAsync(validationToken);
            var optionsTask = Facade.GetOptionsValidationReportsAsync(validationToken);
            await Task.WhenAll(sourceTask, optionsTask);
            if (route.IsRetired || generation != _validationGeneration)
            {
                return;
            }

            var sourceResult = await sourceTask;
            var sourceError = sourceResult;
            var report = sourceResult.Data;
            if (sourceResult.IsFailure() || report is null)
            {
                _runtimeValidationError = sourceError.Message ?? L["Validation:Unavailable"].Value;
                _runtimeValidationReport = null;
            }
            else
            {
                _runtimeValidationReport = report;
            }

            var optionsResult = await optionsTask;
            var optionsError = optionsResult;
            var attempts = optionsResult.Data;
            if (optionsResult.IsFailure() || attempts is null)
            {
                _optionsValidationError = optionsError.Message ?? L["Validation:Unavailable"].Value;
                _optionsValidationReports = [];
            }
            else
            {
                _optionsValidationReports = attempts;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_validationCancellation, cancellation)) _validationCancellation = null;
            if (!route.IsRetired && generation == _validationGeneration)
            {
                _validationLoading = false;
            }
        }
    }

    private void OpenGate(int panelIndex) => SetQuery("sheet", panelIndex == OPTIONS_VALIDATION_PANEL ? "options" : "validation");
    private void CloseRuntimeValidationPopover()
    {
        _runtimeValidationPopoverOpen = false;
        if (Sheet is "validation" or "options") SetQuery("sheet", null);
    }

    private static ConfigurationValidationIssue ToUiValidationIssue(ConfigurationRuntimeValidationIssue issue)
        => ConfigurationValidationPresentation.FromRuntime(issue);

    private async Task SynchronizeRouteTargetAsyncCore(
        ConfigurationOperationLifetime route, CancellationToken token, bool refresh = false)
    {
        var requestedKey = _routeIdentity?.DefinitionKey;
        var hasTarget = !string.IsNullOrWhiteSpace(requestedKey);
        _selectionNotice = null;
        var summary = hasTarget
            ? _definitions.FirstOrDefault(d => SameDefinition(d.DefinitionKey, requestedKey))
            : refresh && _selectedSummary is { } previous
                ? _definitions.FirstOrDefault(d => SameDefinition(d.DefinitionKey, previous.DefinitionKey))
                : null;
        if (hasTarget && summary is null)
        {
            ClearSelectedDefinition();
            _selectionNotice = L[_metadataStoreDiagnostic is null
                ? "State:Definitions:RequestedDefinitionNotFound"
                : "State:Definitions:RequestedDefinitionUnresolved", requestedKey!].Value;
            return;
        }

        summary ??= _definitions.FirstOrDefault(d => d.CanMutate && _lifecycleFilter.Includes(d.LifecycleState))
                    ?? _definitions.FirstOrDefault(d => d.CanManage && _lifecycleFilter.Includes(d.LifecycleState));
        if (summary is null)
        {
            ClearSelectedDefinition();
            return;
        }
        IncludeSelectedLifecycle(summary);
        if (!summary.CanManage)
        {
            ClearSelectedDefinition();
            _selectedSummary = summary;
            return;
        }

        if (!refresh && SameDefinition(_selectedSummary?.DefinitionKey, summary.DefinitionKey))
        {
            // A path-only navigation may arrive during a definition read. The winning read applies the latest path.
            if (_selectedDefinition is not null) ApplyRoutePath();
            if (_selectedDefinition is not null || _loadingDefinition) return;
        }
        var selection = SelectDefinitionAsyncCore(summary, route, token);
        var selectionGeneration = _selectionGeneration;
        if (await selection && !route.IsRetired && selectionGeneration == _selectionGeneration &&
            (hasTarget || !refresh || SameDefinition(_routeIdentity?.DefinitionKey, summary.DefinitionKey)))
            ApplyRoutePath();
    }

    private void IncludeSelectedLifecycle(ConfigurationDefinitionSummary summary)
    {
        if (!_lifecycleFilter.Includes(summary.LifecycleState))
        {
            _lifecycleFilter = summary.LifecycleState == ConfigurationDefinitionLifecycleState.Retired
                ? ConfigurationDefinitionLifecycleFilter.Retired : ConfigurationDefinitionLifecycleFilter.Active;
            ResetSearchIndex();
        }
    }

    private static bool SameDefinition(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private void ApplyRoutePath()
    {
        try
        {
            var pathText = _routeIdentity?.Path;
            var path = string.IsNullOrWhiteSpace(pathText) ? LogicalPath.Root : LogicalPath.Parse(pathText);
            JumpToCurrentDefinitionPath(path);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            Snackbar.Add($"{L["Common:Errors:InvalidPath"]}: {ex.Message}", Severity.Error);
        }
    }

    private Task ShowDefinitionMetadataProblemAsync(ConfigurationDefinitionSummary summary) =>
        RunOwnedAsync((route, token) => ShowDefinitionMetadataProblemAsyncCore(summary, route, token));

    private async Task ShowDefinitionMetadataProblemAsyncCore(ConfigurationDefinitionSummary summary, ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (summary.MetadataDiagnostic is null)
        {
            return;
        }

        var parameters = new DialogParameters<ConfigurationDefinitionMetadataProblemDialog>();
        parameters.Add(dialog => dialog.Definition, summary);
        await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationDefinitionMetadataProblemDialog>(
            L["State:Definitions:ProblemDetailsTitle", summary.DisplayName],
            parameters,
            new DialogOptions
            {
                MaxWidth = MaxWidth.Medium,
                FullWidth = true,
                CloseButton = true
            }));
    }

    private Task SelectDefinitionAsync(ConfigurationDefinitionSummary summary)
    {
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
            { ["definitionKey"] = summary.DefinitionKey, ["path"] = null, ["sheet"] = null }));
        return Task.CompletedTask;
    }

    private async Task<bool> SelectDefinitionAsyncCore(ConfigurationDefinitionSummary summary, ConfigurationOperationLifetime route, CancellationToken token)
    {
        _selectionCancellation?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _selectionCancellation = cancellation;
        var generation = ++_selectionGeneration;
        var valueGeneration = ++_valueReadGeneration;
        var selectionToken = cancellation.Token;
        var changing = !SameDefinition(_selectedDefinition?.DefinitionKey, summary.DefinitionKey);
        _selectedSummary = summary;
        _selectionNotice = null;
        _loadingDefinition = true;
        if (changing) ResetSelectedDefinitionState();
        bool IsCurrent() => !route.IsRetired && !selectionToken.IsCancellationRequested
                            && generation == _selectionGeneration && valueGeneration == _valueReadGeneration;
        try
        {
            var result = await Facade.GetDefinitionStateAsync(summary.DefinitionKey);
            if (!IsCurrent()) return false;
            var definitionState = result.Data;
            if (result.IsFailure() || definitionState is null)
            {
                _selectionNotice = result.Message ?? L["Common:Errors:LoadFailed"].Value;
                ResetSelectedDefinitionState();
                return false;
            }

            ApplyDefinitionState(definitionState, resetSelection: changing);
            await LoadExternalEffectiveSourcesAsyncCore(route, selectionToken, generation, valueGeneration);
            if (!IsCurrent()) return false;
            RebuildNodeSearchMatches();
            return true;
        }
        catch (OperationCanceledException) when (selectionToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return false;
            _selectionNotice = ex.Message;
            ResetSelectedDefinitionState();
            return false;
        }
        finally
        {
            if (ReferenceEquals(_selectionCancellation, cancellation)) _selectionCancellation = null;
            if (!route.IsRetired && generation == _selectionGeneration) _loadingDefinition = false;
        }
    }

    private Task LoadEffectiveValuesAsync() =>
        RunOwnedAsync((route, token) => LoadEffectiveValuesAsyncCore(route, token));

    private async Task LoadEffectiveValuesAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (_selectedDefinition is not null && _selectedSummary is { CanManage: true } summary && !_loadingDefinition)
            await SelectDefinitionAsyncCore(summary, route, token);
    }

    private void ApplyDefinitionState(ConfigurationDefinitionState state, bool resetSelection)
    {
        var selectedPath = resetSelection ? LogicalPath.Root : _selectedNode?.RelativePath ?? LogicalPath.Root;
        _selectedDefinition = state.Definition;
        ClearEditableScope();
        _selectedStoreVersion = state.EffectiveValueVersion;
        _startupCandidate = state.StartupCandidate;
        _startupStatus = state.StartupStatus;
        _isUnpersisted = state.IsUnpersisted;
        _definitionDetails[state.Definition.DefinitionKey] = state.Definition;
        _searchValues[state.Definition.DefinitionKey] = state.EffectiveValues;
        _selectedNode = ResolveNodeByPath(state.Definition.Root, selectedPath) ?? state.Definition.Root;
        _effectiveValues.Clear();
        foreach (var effectiveValue in state.EffectiveValues)
        {
            _effectiveValues[effectiveValue.LogicalPath] = effectiveValue;
        }

        _externalEffectiveSources.Clear();
        if (resetSelection)
        {
            _highlightedPath = null;
            _highlightedRowPath = null;
        }
    }

    private async Task LoadExternalEffectiveSourcesAsyncCore(
        ConfigurationOperationLifetime route, CancellationToken token, long generation, long valueGeneration)
    {
        var definition = _selectedDefinition;
        bool IsCurrent() => !route.IsRetired && !token.IsCancellationRequested && generation == _selectionGeneration
                            && valueGeneration == _valueReadGeneration && ReferenceEquals(definition, _selectedDefinition);
        if (definition is { Kind: ConfigurationKind.Managed })
        {
            var snapshotResult = await Facade.GetEditableScopeSnapshotAsync(definition.DefinitionKey, LogicalPath.Root);
            if (!IsCurrent()) return;
            if (snapshotResult.IsFailure() || snapshotResult.Data is not { } snapshot)
            {
                ReportEditableScopeFailure(snapshotResult);
            }
            else AdoptEditableScopeSnapshot(snapshot);
            return;
        }

        if (definition?.Origin != ConfigurationDefinitionOrigin.LocalScan) return;

        var nodes = EnumerateNodes(definition.Root)
            .Where(static node => !node.IsScalarCollection() && node.NodeKind is (ConfigurationNodeKind.Object or ConfigurationNodeKind.Dictionary or ConfigurationNodeKind.List))
            .ToArray();
        var result = await Facade.GetSourceChainsAsync(
            definition.DefinitionKey,
            nodes.Select(static node => node.RelativePath).ToArray());
        if (!IsCurrent()) return;
        var sourceChains = result.Data;
        if (result.IsFailure() || sourceChains is null)
        {
            return;
        }

        for (var index = 0; index < nodes.Length; index++)
        {
            var externalSource = ResolveExternalEffectiveSource(nodes[index], sourceChains[index]);
            if (externalSource is not null)
            {
                _externalEffectiveSources[nodes[index].RelativePath] = externalSource;
            }
        }
    }

    private void ClearEditableScope(bool needsReload = false)
    {
        _selectedEditableScope = null;
        _editableScopeNeedsReload = needsReload;
    }

    private void ReportEditableScopeFailure(Result<ConfigurationEditableScopeSnapshot> result)
    {
        ClearEditableScope(result.Status == ResultStatus.Conflict);
        if (!_editableScopeNeedsReload)
            Snackbar.Add($"{L["Common:Errors:LoadFailed"]}: {result.Message}", Severity.Error);
    }

    private void AdoptEditableScopeSnapshot(ConfigurationEditableScopeSnapshot snapshot)
    {
        var selectedPath = _selectedNode?.RelativePath ?? LogicalPath.Root;
        _selectedDefinition = snapshot.Definition;
        _definitionDetails[snapshot.Definition.DefinitionKey] = snapshot.Definition;
        _selectedNode = ResolveNodeByPath(snapshot.Definition.Root, selectedPath) ?? snapshot.Definition.Root;
        _selectedStoreVersion = snapshot.PersistedDocument?.Version;
        _isUnpersisted = snapshot.Scope.Value.IsUnpersisted;
        _effectiveValues.Clear();
        _externalEffectiveSources.Clear();
        foreach (var entry in snapshot.Values)
            _effectiveValues[entry.Value.LogicalPath] = entry.Value;
        foreach (var entry in snapshot.Values)
        {
            if (ConfigurationUiSensitivity.ResolveNode(snapshot.Definition.Root, entry.Value.LogicalPath) is not { NodeKind: not ConfigurationNodeKind.Scalar } node)
                continue;
            var external = ResolveExternalEffectiveSource(node, entry.SourceChain);
            if (external is not null) _externalEffectiveSources[entry.Value.LogicalPath] = external;
        }

        _selectedEditableScope = snapshot;
        _editableScopeNeedsReload = false;
        _searchValues[snapshot.Definition.DefinitionKey] = snapshot.Values.Select(entry => entry.Value).ToArray();
    }

    private ConfigurationSourceDescriptor? ResolveExternalEffectiveSource(
        ConfigurationNodeDefinition node,
        ConfigurationSourceChain sourceChain)
    {
        // Complex values can be composed from several providers. Prefer exact external winners from
        // already loaded scalar descendants, then fall back to the aggregate source chain for dynamic collections.
        var descendantSource = _effectiveValues
            .Where(pair => ConfigurationPathTokenizer.StartsWith(pair.Key, node.RelativePath))
            .Select(pair => pair.Value.EffectiveSource)
            .Where(IsExternalSource)
            .OrderByDescending(source => source!.PriorityIndex)
            .FirstOrDefault();

        return descendantSource
               ?? (sourceChain.Kind == ConfigurationKind.Startup ? sourceChain.StartupValues : sourceChain.Values)
                   .Where(value => value.IsEffective)
                   .Select(value => value.Source)
                   .FirstOrDefault(IsExternalSource);
    }

    private static bool IsExternalSource(ConfigurationSourceDescriptor? source)
    {
        return source is { Kind: not ConfigurationSourceKind.MonicaEffectiveStore };
    }

    private Task ReloadSelectedEffectiveValuesAndValidationAsync() =>
        RunOwnedAsync((route, token) => ReloadSelectedEffectiveValuesAndValidationAsyncCore(route, token));

    private async Task ReloadSelectedEffectiveValuesAndValidationAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        await LoadEffectiveValuesAsyncCore(route, token);
        if (route.IsRetired) return;
        await RefreshPendingChangeBaselinesAsyncCore(route, token);
        if (route.IsRetired) return;
        await LoadRuntimeValidationReportAsyncCore(route, token);
        if (route.IsRetired) return;
        if (_reloadStatusButton is not null)
        {
            await _reloadStatusButton.RefreshAsync();
        }
    }

    private Task OnRuntimeConfigurationReloadedAsync() =>
        RunOwnedAsync((route, token) => OnRuntimeConfigurationReloadedAsyncCore(route, token));

    private async Task OnRuntimeConfigurationReloadedAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        await LoadEffectiveValuesAsyncCore(route, token);
        if (route.IsRetired) return;
        await RefreshPendingChangeBaselinesAsyncCore(route, token);
        if (route.IsRetired) return;
        await LoadRuntimeValidationReportAsyncCore(route, token);
    }

    private ConfigurationEffectiveValue? GetEffectiveValue(ConfigurationNodeDefinition node)
    {
        return _effectiveValues.GetValueOrDefault(node.RelativePath);
    }

    private ConfigurationSourceDescriptor? GetExternalEffectiveSource(ConfigurationNodeDefinition node)
    {
        return _externalEffectiveSources.GetValueOrDefault(node.RelativePath);
    }

    private Task<Result<ConfigurationDefinitionDetail>> LoadDefinitionDetailAsync(string definitionKey) =>
        RunOwnedAsync((route, token) => LoadDefinitionDetailAsyncCore(definitionKey, route, token));

    private async Task<Result<ConfigurationDefinitionDetail>> LoadDefinitionDetailAsyncCore(string definitionKey, ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (_definitionDetails.TryGetValue(definitionKey, out var cachedDefinition))
        {
            return Result.Success(new ConfigurationDefinitionDetail
            {
                Definition = cachedDefinition
            });
        }

        var catalogGeneration = _catalogGeneration;
        var result = await Facade.GetDefinitionAsync(definitionKey);
        token.ThrowIfCancellationRequested();
        var detail = result.Data;
        if (!result.IsFailure() && detail is not null && catalogGeneration == _catalogGeneration)
        {
            _definitionDetails.TryAdd(definitionKey, detail.Definition);
        }

        return result;
    }

    private static IEnumerable<ConfigurationNodeDefinition> EnumerateNodes(ConfigurationNodeDefinition node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var descendant in EnumerateNodes(child))
            {
                yield return descendant;
            }
        }
    }

    private void RebuildNodeSearchMatches()
    {
        var matches = new Dictionary<string, IReadOnlyList<ConfigurationNodeSearchMatch>>(StringComparer.OrdinalIgnoreCase);
        if (_searchTerms.Count > 0)
        {
            foreach (var definition in _definitionDetails.Values)
            {
                var hits = ConfigurationCatalogSearch.FindNodeMatches(definition, _searchTerms,
                    _loadedValueMode ? _searchValues.GetValueOrDefault(definition.DefinitionKey) : null);
                if (hits.Count > 0) matches[definition.DefinitionKey] = hits;
            }
        }
        _nodeSearchMatches = matches;
    }

    private IEnumerable<ConfigurationNodeDefinition> EnumerateSectionNodes(ConfigurationNodeDefinition root)
    {
        yield return root;
        foreach (var node in EnumerateNodes(root).Where(node => node.RelativePath.Depth > 0 && !IsSimpleEditableNode(node)))
        {
            yield return node;
        }
    }

    private ConfigurationSectionItem BuildSectionItem(ConfigurationNodeDefinition node)
    {
        var isRoot = node.RelativePath.Depth == 0;
        var scalarCount = EnumerateNodes(node).Count(IsSimpleEditableNode);
        return new ConfigurationSectionItem(
            node,
            GetNodeLabel(node),
            isRoot ? L["State:Sections:RootDescription"].Value : node.Description,
            isRoot ? L["State:Tree:Root"].Value : node.RelativePath.ToCanonicalString(),
            SectionIcon(node),
            scalarCount);
    }

    private string GetNodeLabel(ConfigurationNodeDefinition node)
    {
        if (node.RelativePath.Depth == 0)
        {
            return L["State:Tree:Root"];
        }

        if (string.IsNullOrWhiteSpace(node.DisplayName)
            || string.Equals(node.DisplayName, node.Name, StringComparison.OrdinalIgnoreCase))
        {
            return node.Name;
        }

        return node.DisplayName!;
    }

    private static string SectionIcon(ConfigurationNodeDefinition node)
    {
        return node.NodeKind switch
        {
            ConfigurationNodeKind.Dictionary => MoIcons.Braces,
            ConfigurationNodeKind.List => MoIcons.List,
            _ when node.RelativePath.Depth == 0 => MoIcons.Home,
            _ => MoIcons.Folder
        };
    }

    private static bool IsSimpleEditableNode(ConfigurationNodeDefinition node)
    {
        return node.NodeKind == ConfigurationNodeKind.Scalar || node.IsScalarCollection();
    }

    private bool IsSelectedNode(ConfigurationNodeDefinition node)
    {
        return _selectedNode?.RelativePath.Equals(node.RelativePath) is true;
    }

    private Task OnSelectedNodeChanged(ConfigurationNodeDefinition? node)
    {
        _selectedNode = node;
        _highlightedPath = null;
        _highlightedRowPath = null;
        if (_selectedSummary is { } summary)
        {
            var path = node?.RelativePath.Depth > 0 ? node.RelativePath.ToCanonicalString() : null;
            _routeIdentity = (summary.DefinitionKey, path);
            var url = NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
                { ["definitionKey"] = summary.DefinitionKey, ["path"] = path });
            if (url != NavigationManager.Uri) NavigationManager.NavigateTo(url, replace: true);
        }
        return Task.CompletedTask;
    }

    private Task OnSearchChanged(string searchText) =>
        RunOwnedAsync((route, token) => OnSearchChangedCore(searchText, route, token));

    private async Task OnSearchChangedCore(string searchText, ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (_searchText == searchText) return;
        _searchDebounceCancellation?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _searchDebounceCancellation = cancellation;
        _searchText = searchText;
        ResetSearchIndex();
        try
        {
            await Task.Delay(180, cancellation.Token);
            if (route.IsRetired || cancellation.IsCancellationRequested) return;
            _observedSearch = _searchTerms.Count == 0 ? null : searchText;
            SetQuery("q", _observedSearch);
            if (_catalogLoaded) await EnsureDefinitionDetailsAsyncCore(route, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_searchDebounceCancellation, cancellation)) _searchDebounceCancellation = null;
        }
    }

    private Task OnLifecycleFilterChangedAsync(ConfigurationDefinitionLifecycleFilter lifecycleFilter) =>
        RunOwnedAsync(async (route, token) =>
    {
        if (_lifecycleFilter == lifecycleFilter) return;
        _lifecycleFilter = lifecycleFilter;
        _observedLifecycle = lifecycleFilter == ConfigurationDefinitionLifecycleFilter.Active ? null : lifecycleFilter.ToString();
        ResetSearchIndex();
        var query = new Dictionary<string, object?>
        {
            ["lifecycle"] = _observedLifecycle
        };
        if (_selectedSummary is null || !lifecycleFilter.Includes(_selectedSummary.LifecycleState))
        {
            var next = _definitions.FirstOrDefault(d => d.CanManage && lifecycleFilter.Includes(d.LifecycleState));
            query["definitionKey"] = next?.DefinitionKey;
            query["path"] = null;
            query["sheet"] = null;
            if (next is null)
            {
                ClearSelectedDefinition();
                _selectionNotice = null;
                _routeIdentity = (null, null);
            }
        }
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(query), replace: true);
        await EnsureDefinitionDetailsAsyncCore(route, token);
    });

    private ConfigurationDefinitionSummary[] IndexableDefinitions() =>
        _definitions.Where(d => d.CanManage && _lifecycleFilter.Includes(d.LifecycleState)).ToArray();

    private bool IsIndexed(ConfigurationDefinitionSummary summary) =>
        _definitionDetails.ContainsKey(summary.DefinitionKey) &&
        (!_loadedValueMode || _searchValues.ContainsKey(summary.DefinitionKey));

    private void ResetSearchIndex()
    {
        _searchIndexCancellation?.Cancel();
        _searchTerms = ConfigurationCatalogSearch.Tokenize(_searchText);
        RebuildNodeSearchMatches();
        var indexable = IndexableDefinitions();
        _totalIndexableDefinitions = indexable.Length;
        _indexedDefinitionCount = indexable.Count(IsIndexed);
        _indexingSearch = _searchTerms.Count > 0 && _indexedDefinitionCount < _totalIndexableDefinitions;
    }

    private async Task EnsureDefinitionDetailsAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (route.IsRetired || token.IsCancellationRequested) return;
        _searchIndexCancellation?.Cancel();
        if (_searchTerms.Count == 0)
        {
            _indexingSearch = false;
            return;
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _searchIndexCancellation = cancellation;
        var indexToken = cancellation.Token;
        var catalogGeneration = _catalogGeneration;
        var includeValues = _loadedValueMode;
        var indexable = IndexableDefinitions();
        _totalIndexableDefinitions = indexable.Length;
        _indexedDefinitionCount = indexable.Count(IsIndexed);
        var remaining = indexable.Where(d => !IsIndexed(d)).ToArray();
        _indexingSearch = remaining.Length > 0;
        bool IsCurrent() => !route.IsRetired && !indexToken.IsCancellationRequested && catalogGeneration == _catalogGeneration;
        var completed = 0;

        try
        {
            await Task.WhenAll(remaining.Select(IndexDefinitionAsync));
        }
        catch (OperationCanceledException) when (indexToken.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_searchIndexCancellation, cancellation))
            {
                _searchIndexCancellation = null;
                if (IsCurrent())
                {
                    _indexingSearch = false;
                    RebuildNodeSearchMatches();
                    await InvokeAsync(StateHasChanged);
                }
            }
        }

        async Task IndexDefinitionAsync(ConfigurationDefinitionSummary summary)
        {
            await _searchIndexSlots.WaitAsync(indexToken);
            try
            {
                if (!IsCurrent()) return;
                var key = summary.DefinitionKey;
                if (includeValues && !_searchValues.ContainsKey(key))
                {
                    var result = await Facade.GetDefinitionStateAsync(key);
                    if (!IsCurrent()) return;
                    if (result.Data is { } snapshot)
                    {
                        if (_searchValues.TryAdd(key, snapshot.EffectiveValues))
                            _definitionDetails[key] = snapshot.Definition;
                    }
                }
                else if (!_definitionDetails.ContainsKey(key))
                {
                    var result = await Facade.GetDefinitionAsync(key);
                    if (!IsCurrent()) return;
                    if (result.Data is { } detail) _definitionDetails.TryAdd(key, detail.Definition);
                }

                // Report completed attempts, including unavailable reads, rather than promising an index that never finishes.
                _indexedDefinitionCount++;
                if (++completed % 6 == 0 || completed == remaining.Length)
                {
                    RebuildNodeSearchMatches();
                    await InvokeAsync(StateHasChanged);
                }
            }
            finally
            {
                _searchIndexSlots.Release();
            }
        }
    }

    private Task SelectSearchMatchAsync(ConfigurationNodeSearchMatch match) =>
        RunOwnedAsync((route, token) => SelectSearchMatchAsyncCore(match, route, token));

    private async Task SelectSearchMatchAsyncCore(ConfigurationNodeSearchMatch match, ConfigurationOperationLifetime route, CancellationToken token)
    {
        await JumpToConfigurationPathAsyncCore(match.DefinitionKey, match.Node.RelativePath, null, route, token);
    }

    private static ConfigurationNodeDefinition? ResolveNodeByPath(ConfigurationNodeDefinition? root, LogicalPath path)
    {
        return root is null
            ? null
            : EnumerateNodes(root).FirstOrDefault(node => node.RelativePath.Equals(path));
    }

    private static ConfigurationNodeDefinition? ResolveSchemaNodeByPath(ConfigurationNodeDefinition? root, LogicalPath path)
    {
        var current = root;
        foreach (var segment in path.Segments)
        {
            current = segment switch
            {
                PropertySegment property => current?.Children.FirstOrDefault(child =>
                    string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase)),
                DictionaryKeySegment => current?.DictionaryTemplate?.ValueTemplate,
                ListItemKeySegment or ListIndexSegment => current?.ListTemplate?.ItemTemplate,
                _ => null
            };

            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    private Task OpenSaveGroupDialog() =>
        RunOwnedAsync((route, token) => OpenSaveGroupDialogCore(route, token));

    private async Task OpenSaveGroupDialogCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var changes = StateStore.GetPending().ToArray();
        var validationIssues = StateStore.GetValidationIssues().ToArray();
        if (await ShouldBlockSaveForRuntimeVersionDriftAsyncCore(changes, route, token))
        {
            return;
        }

        if (route.IsRetired) return;
        var parameters = new DialogParameters<SaveMutationGroupDialog>();
        parameters.Add(dialog => dialog.Changes, changes);
        parameters.Add(dialog => dialog.ValidationIssues, validationIssues);
        parameters.Add(dialog => dialog.AllowDock, !Docked);
        var store = StateStore;
        parameters.Add(dialog => dialog.Applied,
            EventCallback.Factory.Create<ConfigurationMutationGroupApplyResult>(store, applied =>
            {
                ReconcileAppliedChanges(store, changes, applied);
                return Task.CompletedTask;
            }));
        parameters.Add(
            dialog => dialog.UndoRequested,
            EventCallback.Factory.Create<ConfigurationPendingReviewUndoRequest>(store, request =>
                UndoPendingReviewAsync(request, route, store, changes, validationIssues)));
        var result = await route.ShowDialogAsync(() => DialogService.ShowAsync<SaveMutationGroupDialog>(L["Dialogs:SaveGroup:Title"], parameters, new DialogOptions
        {
            MaxWidth = MaxWidth.False,
            FullWidth = true,
            CloseOnEscapeKey = true
        }));
        if (result is { Canceled: false, Data: SaveMutationGroupDialogResult { ApplyResult: { } persisted } })
        {
            ReconcileAppliedChanges(store, changes, persisted);
        }
        if (route.IsRetired) return;
        if (result is not { Canceled: false })
        {
            return;
        }

        if (result.Data is SaveMutationGroupDialogResult { DockReviewRequested: true })
        {
            if (!Docked) ToggleDock();
            return;
        }

        if (result.Data is SaveMutationGroupDialogResult { JumpChangeTarget: { } jumpChangeTarget })
        {
            await JumpToPendingChangeAsync(jumpChangeTarget);
            return;
        }

        if (result.Data is SaveMutationGroupDialogResult { JumpTarget: { } jumpTarget })
        {
            await JumpToValidationIssueAsync(jumpTarget);
            return;
        }

        if (result.Data is SaveMutationGroupDialogResult { ConcurrencyConflictMessage: { } conflictMessage })
        {
            await RefreshPendingChangeBaselinesAsyncCore(route, token);
            if (route.IsRetired) return;
            Snackbar.Add($"{L["Group:ConcurrencyConflict"]} {conflictMessage}", Severity.Warning);
            return;
        }

        if (result.Data is SaveMutationGroupDialogResult { ApplyResult: { } applyResult })
        {
            if (applyResult.Status == ConfigurationMutationGroupApplyStatus.PartiallyApplied)
            {
                await RefreshPendingChangeBaselinesAsyncCore(route, token);
                if (route.IsRetired) return;
                Snackbar.Add(L["Group:PartiallyApplied"], Severity.Warning);
            }
            else
            {
                await RefreshPendingCount();
                Snackbar.Add(L["Group:Saved"], Severity.Success);
            }

            await ReloadSelectedEffectiveValuesAndValidationAsyncCore(route, token);
            if (route.IsRetired) return;
            if (applyResult.PostCommitIssues.Count > 0)
            {
                await ShowPostCommitIssuesAsyncCore(applyResult.PostCommitIssues, route, token);
            }
        }
    }

    private Task ShowPostCommitIssuesAsync(IReadOnlyList<ConfigurationPostCommitIssue> issues) =>
        RunOwnedAsync((route, token) => ShowPostCommitIssuesAsyncCore(issues, route, token));

    private async Task ShowPostCommitIssuesAsyncCore(IReadOnlyList<ConfigurationPostCommitIssue> issues, ConfigurationOperationLifetime route, CancellationToken token)
    {
        var parameters = new DialogParameters<ConfigurationPostCommitIssuesDialog>();
        parameters.Add(dialog => dialog.Issues, issues);
        await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationPostCommitIssuesDialog>(
            L["Dialogs:PostCommitIssues:Title"],
            parameters,
            ConfigurationPostCommitIssuesDialog.DefaultOptions));
    }

    private Task UndoAll()
    {
        if (_disposed) return Task.CompletedTask;
        StateStore.Clear();
        return Task.CompletedTask;
    }

    private Task UndoPendingReviewAsync(
        ConfigurationPendingReviewUndoRequest request,
        ConfigurationOperationLifetime route,
        ConfigurationStateStore store,
        IReadOnlyList<PendingChange> changes,
        IReadOnlyList<ConfigurationValidationIssue> issues)
    {
        if (_disposed) return Task.CompletedTask;
        ReconcileReviewedUndo(route, store, changes, issues, request);
        return Task.CompletedTask;
    }

    private Task OpenImportDialog() =>
        RunOwnedAsync((route, token) => OpenImportDialogCore(route, token));

    private async Task OpenImportDialogCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var result = await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationImportDialog>(
            L["ImportExport:Import:Title"],
            new DialogOptions
            {
                MaxWidth = MaxWidth.False,
                FullWidth = true
            }));
        if (route.IsRetired) return;
        if (result is not { Canceled: false, Data: ConfigurationImportReport report })
        {
            return;
        }

        var mergedCount = 0;
        foreach (var draft in report.Drafts.Where(draft => draft.HasState))
            mergedCount += StateStore.MergeImportDraft(draft);

        await RefreshPendingCount();
        var conflictCount = report.Changes.Count - mergedCount;
        Snackbar.Add(L["ImportExport:Import:Staged", mergedCount, report.ValidationIssues.Count], Severity.Success);
        if (conflictCount > 0)
            Snackbar.Add(L["ImportExport:Import:AncestorDraftConflict", conflictCount], Severity.Warning);
    }

    private Task OpenExportDialog(string? definitionKey, string? definitionDisplayName) =>
        RunOwnedAsync((route, token) => OpenExportDialogCore(definitionKey, definitionDisplayName, route, token));

    private async Task OpenExportDialogCore(string? definitionKey, string? definitionDisplayName, ConfigurationOperationLifetime route, CancellationToken token)
    {
        var parameters = new DialogParameters<ConfigurationExportDialog>();
        parameters.Add(dialog => dialog.DefinitionKey, definitionKey);
        parameters.Add(dialog => dialog.DefinitionDisplayName, definitionDisplayName);
        await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationExportDialog>(L["ImportExport:Export:Title"], parameters, new DialogOptions
        {
            MaxWidth = MaxWidth.Medium,
            FullWidth = true
        }));
    }

    private Task OpenSelectedDefinitionJsonEditAsync() =>
        RunOwnedAsync((route, token) => OpenSelectedDefinitionJsonEditAsyncCore(route, token));

    private async Task OpenSelectedDefinitionJsonEditAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var definition = _selectedDefinition;
        if (definition is null || !CanMutateSelectedDefinition)
        {
            return;
        }

        try
        {
            var selectionGeneration = _selectionGeneration;
            var valueGeneration = _valueReadGeneration;
            var snapshotResult = await Facade.GetEditableScopeSnapshotAsync(definition.DefinitionKey, LogicalPath.Root);
            if (route.IsRetired || selectionGeneration != _selectionGeneration || valueGeneration != _valueReadGeneration
                || !ReferenceEquals(definition, _selectedDefinition)) return;
            if (snapshotResult.IsFailure() || snapshotResult.Data is not { } snapshot)
            {
                ReportEditableScopeFailure(snapshotResult);
                return;
            }

            AdoptEditableScopeSnapshot(snapshot);
            var scalarValues = snapshot.Values
                .ToDictionary(entry => entry.Value.LogicalPath, entry => entry.Value);
            var parameters = new DialogParameters<ConfigurationJsonEditDialog>();
            parameters.Add(dialog => dialog.Definition, snapshot.Definition);
            parameters.Add(dialog => dialog.Node, snapshot.Definition.Root);
            parameters.Add(dialog => dialog.EffectiveValue, snapshot.Scope.Value);
            parameters.Add(dialog => dialog.EditableScope, snapshot);
            parameters.Add(dialog => dialog.ScalarEffectiveValues, scalarValues);
            parameters.Add(dialog => dialog.PendingChanges, StateStore.GetPending());
            parameters.Add(dialog => dialog.CompactChanges, false);
            var result = await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationJsonEditDialog>(L["ImportExport:JsonEditor:Title"], parameters, ConfigurationJsonEditDialog.Options));
            if (route.IsRetired) return;
            if (result is { Canceled: false, Data: ConfigurationJsonDraftResult draft })
            {
                if (!StateStore.TryReplaceJsonEditorScope(draft))
                {
                    Snackbar.Add(L["ImportExport:JsonEditor:PendingStateUnavailable"], Severity.Warning);
                    return;
                }

                await RefreshPendingCount();
            }
        }
        catch (Exception ex)
        {
            if (route.IsRetired) return;
            Snackbar.Add($"{L["Common:Errors:LoadFailed"]}: {ex.Message}", Severity.Error);
        }
    }

    private void OpenSelectedDefinitionHistory() => OpenDefinitionSheet("history");

    private async Task OpenSelectedDefinitionHistoryAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var definition = _selectedDefinition;
        var allowRollback = CanMutateSelectedDefinition;
        var definitions = _definitions.ToArray();
        var storeVersion = _selectedStoreVersion;
        if (definition is null)
        {
            return;
        }

        var request = new ConfigurationHistoryPageRequest
        {
            DefinitionKey = definition.DefinitionKey
        };
        var result = await Facade.QueryHistoryPageAsync(request);
        if (route.IsRetired || !ReferenceEquals(definition, _selectedDefinition)) return;
        var error = result;
        var page = result.Data;
        if (result.IsFailure() || page is null)
        {
            Snackbar.Add($"{L["Common:Errors:LoadFailed"]}: {error.Message}", Severity.Error);
            return;
        }

        var parameters = new DialogParameters<ConfigurationHistoryDiffDialog>();
        parameters.Add(dialog => dialog.HistoryRequest, request);
        parameters.Add(dialog => dialog.InitialPage, page);
        parameters.Add(dialog => dialog.Definitions, definitions);
        parameters.Add(dialog => dialog.Definition, definition);
        parameters.Add(dialog => dialog.DefinitionStoreVersion, storeVersion);
        parameters.Add(dialog => dialog.AllowRollback, allowRollback);
        parameters.Add(dialog => dialog.Title, L["History:Dialog:MutationTitle", definition.DisplayName]);
        var dialogResult = await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationHistoryDiffDialog>(L["History:Dialog:Title"], parameters, new DialogOptions
        {
            MaxWidth = MaxWidth.ExtraLarge,
            FullWidth = true
        }));
        if (route.IsRetired) return;
        if (dialogResult is { Canceled: false, Data: ConfigurationHistoryRollbackDialogResult rollback })
        {
            Snackbar.Add(L[rollback.PostCommitIssues.Count == 0 ? "Rollback:Success" : "Rollback:AppliedWithIssues"],
                rollback.PostCommitIssues.Count == 0 ? Severity.Success : Severity.Warning);
            if (rollback.PostCommitIssues.Count > 0)
            {
                await ShowPostCommitIssuesAsyncCore(rollback.PostCommitIssues, route, token);
            }
            if (route.IsRetired) return;
            await LoadEffectiveValuesAsyncCore(route, token);
            if (route.IsRetired) return;
            await RefreshPendingCount();
        }
    }

    private Task OpenSelectedDefinitionPurgeAsync() =>
        RunOwnedAsync((route, token) => OpenSelectedDefinitionPurgeAsyncCore(route, token));

    private async Task OpenSelectedDefinitionPurgeAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (_selectedSummary is null)
        {
            return;
        }

        await OpenDefinitionPurgeAsyncCore(_selectedSummary, route, token);
    }

    private Task OpenDefinitionPurgeAsync(ConfigurationDefinitionSummary summary) =>
        RunOwnedAsync((route, token) => OpenDefinitionPurgeAsyncCore(summary, route, token));

    private async Task OpenDefinitionPurgeAsyncCore(ConfigurationDefinitionSummary summary, ConfigurationOperationLifetime route, CancellationToken token)
    {
        if (summary.LifecycleState != ConfigurationDefinitionLifecycleState.Retired)
        {
            return;
        }

        var previewResult = await Facade.PreviewDefinitionPurgeAsync(summary.DefinitionKey);
        if (route.IsRetired) return;
        var previewError = previewResult;
        var preview = previewResult.Data;
        if (previewResult.IsFailure() || preview is null)
        {
            Snackbar.Add(
                L["DefinitionPurge:Messages:PreviewFailed", previewError.Message ?? string.Empty],
                Severity.Error);
            return;
        }

        var parameters = new DialogParameters<ConfigurationDefinitionPurgeDialog>();
        parameters.Add(dialog => dialog.Preview, preview);
        var dialogResult = await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationDefinitionPurgeDialog>(
            L["DefinitionPurge:Title", preview.DisplayName],
            parameters,
            new DialogOptions
            {
                MaxWidth = MaxWidth.Medium,
                FullWidth = true,
                CloseButton = true
            }));
        if (route.IsRetired) return;
        if (dialogResult is not { Canceled: false, Data: ConfigurationDefinitionPurgeRequest request })
        {
            return;
        }

        var purgeResult = await Facade.PurgeDefinitionAsync(request);
        if (!purgeResult.IsFailure()) StateStore.UndoScope(request.DefinitionKey, LogicalPath.Root);
        if (route.IsRetired) return;
        var purgeError = purgeResult;
        if (purgeResult.IsFailure())
        {
            Snackbar.Add(
                L["DefinitionPurge:Messages:PurgeFailed", purgeError.Message ?? string.Empty],
                Severity.Error);
            return;
        }

        Snackbar.Add(L["DefinitionPurge:Messages:Succeeded", preview.DisplayName], Severity.Success);
        await LoadDefinitionsAsyncCore(route, token);
    }

    private void OpenDefinitionSources() => OpenDefinitionSheet("sources");

    private async Task OpenDefinitionSourcesAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var definition = _selectedDefinition;
        if (definition is null)
        {
            return;
        }

        var parameters = new DialogParameters<ConfigurationDefinitionSourcesDialog>();
        parameters.Add(dialog => dialog.Definition, definition);
        await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationDefinitionSourcesDialog>(L["Sources:Definition:Title"], parameters, new DialogOptions
        {
            MaxWidth = MaxWidth.ExtraLarge,
            FullWidth = true,
            CloseButton = true,
            CloseOnEscapeKey = true
        }), action => InvokeAsync(action));
    }

    private Task OpenRuntimeIssueSourceChainAsync(ConfigurationValidationIssue issue) =>
        RunOwnedAsync((route, token) => OpenRuntimeIssueSourceChainAsyncCore(issue, route, token));

    private async Task OpenRuntimeIssueSourceChainAsyncCore(ConfigurationValidationIssue issue, ConfigurationOperationLifetime route, CancellationToken token)
    {
        CloseRuntimeValidationPopover();
        var result = await LoadDefinitionDetailAsyncCore(issue.DefinitionKey, route, token);
        if (route.IsRetired) return;
        var error = result;
        var detail = result.Data;
        if (result.IsFailure() || detail is null)
        {
            Snackbar.Add($"{L["Common:Errors:LoadFailed"]}: {error.Message}", Severity.Error);
            return;
        }

        var node = ResolveSchemaNodeByPath(detail.Definition.Root, issue.LogicalPath)
                   ?? ResolveNodeByPathOrNearestAncestor(detail.Definition.Root, issue.LogicalPath);
        if (node is null)
        {
            Snackbar.Add(L["State:RuntimeValidation:SourceChainUnavailable"], Severity.Error);
            return;
        }

        var parameters = new DialogParameters<ConfigurationSourceChainDialog>();
        parameters.Add(dialog => dialog.Definition, detail.Definition);
        parameters.Add(dialog => dialog.Node, node);
        parameters.Add(dialog => dialog.LogicalPath, issue.LogicalPath);
        parameters.Add(dialog => dialog.AllowSourceEdit, false);
        await route.ShowDialogAsync(() => DialogService.ShowAsync<ConfigurationSourceChainDialog>(L["Sources:Chain:Title"], parameters, new DialogOptions
        {
            MaxWidth = MaxWidth.ExtraLarge,
            FullWidth = true
        }));
    }

    private Task RefreshPendingCount()
    {
        _pendingCount = StateStore.GetPending().Count;
        _validationIssueCount = StateStore.GetValidationIssues().Count;
        return Task.CompletedTask;
    }

    private Task RefreshPendingChangeBaselinesAsync() =>
        RunOwnedAsync((route, token) => RefreshPendingChangeBaselinesAsyncCore(route, token));

    private async Task RefreshPendingChangeBaselinesAsyncCore(ConfigurationOperationLifetime route, CancellationToken token)
    {
        var pendingChanges = StateStore.GetPending();
        if (pendingChanges.Count == 0)
        {
            return;
        }

        var refreshedChanges = new List<PendingChange>(pendingChanges.Count);
        foreach (var definitionChanges in pendingChanges.GroupBy(
                     static change => change.DefinitionKey,
                     StringComparer.OrdinalIgnoreCase))
        {
            var selectionGeneration = _selectionGeneration;
            var valueGeneration = _valueReadGeneration;
            var snapshotResult = await Facade.GetEditableScopeSnapshotAsync(definitionChanges.Key, LogicalPath.Root);
            if (route.IsRetired) return;
            var appliesToSelection = selectionGeneration == _selectionGeneration && valueGeneration == _valueReadGeneration
                                     && !_loadingDefinition && SameDefinition(_selectedDefinition?.DefinitionKey, definitionChanges.Key);
            if (snapshotResult.IsFailure() || snapshotResult.Data is not { } snapshot)
            {
                if (appliesToSelection)
                    ClearEditableScope(snapshotResult.Status == ResultStatus.Conflict);
                refreshedChanges.AddRange(definitionChanges.Select(static change => change with { IsBaselineDrifted = true }));
                continue;
            }

            if (appliesToSelection)
            {
                AdoptEditableScopeSnapshot(snapshot);
                RebuildNodeSearchMatches();
            }

            foreach (var change in definitionChanges)
            {
                var reconciled = change.ReconcileWithSnapshot(snapshot, L);
                if (reconciled is not null)
                {
                    refreshedChanges.Add(reconciled);
                }
            }
        }

        StateStore.ReplacePending(MergeRefreshedPendingChanges(pendingChanges, refreshedChanges, StateStore.GetPending()));
        await RefreshPendingCount();
    }

    private Task<bool> ShouldBlockSaveForRuntimeVersionDriftAsync(IReadOnlyList<PendingChange> changes) =>
        RunOwnedAsync((route, token) => ShouldBlockSaveForRuntimeVersionDriftAsyncCore(changes, route, token));

    private async Task<bool> ShouldBlockSaveForRuntimeVersionDriftAsyncCore(IReadOnlyList<PendingChange> changes, ConfigurationOperationLifetime route, CancellationToken token)
    {
        var monicaDefinitionKeys = changes
            .Where(static change => change.TargetKind == ConfigurationMutationTargetKind.MonicaEffectiveStore)
            .Select(static change => change.DefinitionKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (monicaDefinitionKeys.Count == 0)
        {
            return false;
        }

        var statusResult = await Facade.GetRuntimeReloadStatusAsync();
        if (route.IsRetired) return true;
        var error = statusResult;
        var report = statusResult.Data;
        if (statusResult.IsFailure() || report is null)
        {
            Snackbar.Add($"{L["Common:Errors:LoadFailed"]}: {error.Message}", Severity.Error);
            return true;
        }

        var driftedDefinitions = report.Definitions
            .Where(definition =>
                monicaDefinitionKeys.Contains(definition.DefinitionKey)
                && definition.RuntimeLoadedVersion != definition.EffectiveStoreVersion)
            .OrderBy(static definition => definition.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (driftedDefinitions.Length == 0)
        {
            return false;
        }

        var details = string.Join("; ", driftedDefinitions.Select(FormatSaveBlockedReloadDefinition));
        Snackbar.Add(L["State:ReloadStatus:SaveBlockedPendingDefinitions", details], Severity.Warning);
        if (_reloadStatusButton is not null)
        {
            await _reloadStatusButton.OpenAsync(report);
        }

        return true;
    }

    private string FormatSaveBlockedReloadDefinition(ConfigurationDefinitionReloadStatus definition)
    {
        return L["State:ReloadStatus:SaveBlockedDefinitionVersion",
            definition.DisplayName,
            FormatReloadVersion(definition.RuntimeLoadedVersion),
            FormatReloadVersion(definition.EffectiveStoreVersion)].Value;
    }

    private string FormatReloadVersion(long? version)
    {
        return version is null ? L["State:ReloadStatus:UnknownValue"].Value : L["State:ReloadStatus:VersionValue", version.Value].Value;
    }

    private void OnStateStoreChanged()
    {
        if (_disposed)
        {
            return;
        }

        var route = _routeLifetime;
        _pendingStateRender = ObserveStateRenderAsync(route, route.RunAsync(token => InvokeAsync(() =>
        {
            if (!route.IsRetired && !_disposed)
            {
                _pendingCount = StateStore.GetPending().Count;
                _validationIssueCount = StateStore.GetValidationIssues().Count;
                StateHasChanged();
            }
        })));
    }

    private async Task ObserveStateRenderAsync(ConfigurationOperationLifetime route, Task render)
    {
        try { await render; }
        catch (OperationCanceledException) when (route.IsRetired) { }
        catch (Exception exception) { await DispatchExceptionAsync(exception); }
    }

    /// <summary>Removes only still-current captured drafts whose actual persistence outcome applied.</summary>
    internal static void ReconcileAppliedChanges(
        ConfigurationStateStore store, IReadOnlyList<PendingChange> captured, ConfigurationMutationGroupApplyResult result)
    {
        var applied = result.Outcomes.Where(outcome => outcome.Status == ConfigurationMutationOutcomeStatus.Applied)
            .Select(outcome => outcome.RequestId).ToHashSet(StringComparer.Ordinal);
        foreach (var change in captured)
        {
            if (applied.Contains(change.RequestId) && Equals(store.Get(change.DefinitionKey, change.LogicalPath), change))
            {
                store.UndoChange(change.DefinitionKey, change.LogicalPath);
            }
        }
    }

    /// <summary>Undoes only still-current items captured by a live route's review dialog.</summary>
    internal static void ReconcileReviewedUndo(
        ConfigurationOperationLifetime route,
        ConfigurationStateStore store,
        IReadOnlyList<PendingChange> capturedChanges,
        IReadOnlyList<ConfigurationValidationIssue> capturedIssues,
        ConfigurationPendingReviewUndoRequest request)
    {
        if (route.IsRetired) return;
        if (request.Target is ConfigurationPendingReviewUndoTarget.Change or ConfigurationPendingReviewUndoTarget.Definition)
        {
            foreach (var change in capturedChanges)
            {
                if (route.IsRetired) return;
                if (MatchesReviewTarget(change.DefinitionKey, change.LogicalPath, request)
                    && Equals(store.Get(change.DefinitionKey, change.LogicalPath), change))
                {
                    store.UndoChange(change.DefinitionKey, change.LogicalPath);
                }
            }
        }
        if (request.Target is ConfigurationPendingReviewUndoTarget.ValidationIssue or ConfigurationPendingReviewUndoTarget.Definition)
        {
            foreach (var issue in capturedIssues)
            {
                if (route.IsRetired) return;
                if (MatchesReviewTarget(issue.DefinitionKey, issue.LogicalPath, request)
                    && Equals(store.GetValidationIssue(issue.DefinitionKey, issue.LogicalPath), issue))
                {
                    store.ClearValidationIssue(issue.DefinitionKey, issue.LogicalPath);
                }
            }
        }
    }

    private static bool MatchesReviewTarget(string definitionKey, LogicalPath path, ConfigurationPendingReviewUndoRequest request) =>
        string.Equals(definitionKey, request.DefinitionKey, StringComparison.Ordinal)
        && (request.Target == ConfigurationPendingReviewUndoTarget.Definition || path.Equals(request.LogicalPath));

    /// <summary>Merges refreshed baselines only where the draft admitted by that read remains current.</summary>
    internal static IReadOnlyList<PendingChange> MergeRefreshedPendingChanges(
        IReadOnlyList<PendingChange> captured, IReadOnlyList<PendingChange> refreshed, IReadOnlyList<PendingChange> current)
    {
        var originals = captured.ToDictionary(change => change.RequestId, StringComparer.Ordinal);
        var replacements = refreshed.ToDictionary(change => change.RequestId, StringComparer.Ordinal);
        var merged = new List<PendingChange>(current.Count);
        foreach (var change in current)
        {
            if (!originals.TryGetValue(change.RequestId, out var original) || !Equals(original, change))
            {
                merged.Add(change);
            }
            else if (replacements.TryGetValue(change.RequestId, out var replacement))
            {
                merged.Add(replacement);
            }
        }
        return merged;
    }

    private Task JumpToPendingChangeAsync(PendingChange change)
    {
        return JumpToConfigurationPathAsync(
            change.DefinitionKey,
            change.LogicalPath,
            L["Dialogs:SaveGroup:Actions:JumpFailed"].Value);
    }

    private Task JumpToValidationIssueAsync(ConfigurationValidationIssue issue)
    {
        return JumpToConfigurationPathAsync(
            issue.DefinitionKey,
            issue.LogicalPath,
            L["Dialogs:SaveGroup:Validation:JumpFailed"].Value);
    }

    private Task JumpToRuntimeValidationIssueAsync(ConfigurationValidationIssue issue)
    {
        CloseRuntimeValidationPopover();
        return JumpToConfigurationPathAsync(
            issue.DefinitionKey,
            issue.LogicalPath,
            L["State:RuntimeValidation:JumpFailed"].Value);
    }

    private Task JumpToConfigurationPathAsync(string definitionKey, LogicalPath path, string? failureMessage) =>
        RunOwnedAsync((route, token) => JumpToConfigurationPathAsyncCore(definitionKey, path, failureMessage, route, token));

    private async Task JumpToConfigurationPathAsyncCore(string definitionKey, LogicalPath path, string? failureMessage, ConfigurationOperationLifetime route, CancellationToken token)
    {
        var summary = _definitions.FirstOrDefault(definition =>
            string.Equals(definition.DefinitionKey, definitionKey, StringComparison.OrdinalIgnoreCase));
        if (summary is null || !summary.CanManage)
        {
            ShowJumpFailure(failureMessage);
            return;
        }

        var previousFilter = _lifecycleFilter;
        IncludeSelectedLifecycle(summary);
        var pathText = path.Depth == 0 ? null : path.ToCanonicalString();
        _routeIdentity = (summary.DefinitionKey, pathText);
        var needsSelection = !SameDefinition(summary.DefinitionKey, _selectedSummary?.DefinitionKey)
                             || (_selectedDefinition is null && !_loadingDefinition);
        var selection = needsSelection ? SelectDefinitionAsyncCore(summary, route, token) : null;
        var selectionGeneration = _selectionGeneration;
        var next = NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?> {
            ["definitionKey"] = summary.DefinitionKey, ["path"] = pathText, ["sheet"] = null });
        if (next != NavigationManager.Uri) NavigationManager.NavigateTo(next, replace: true);
        if (selection is not null && !await selection) return;
        if (route.IsRetired || selectionGeneration != _selectionGeneration ||
            !SameDefinition(summary.DefinitionKey, _selectedSummary?.DefinitionKey)) return;
        if (_selectedDefinition is not null) ApplyRoutePath();
        if (previousFilter != _lifecycleFilter)
        {
            await EnsureDefinitionDetailsAsyncCore(route, token);
        }
    }

    private bool JumpToCurrentDefinitionPath(LogicalPath path)
    {
        var root = _selectedDefinition?.Root;
        if (root is null)
        {
            return false;
        }

        var dynamicIndex = path.Segments.TakeWhile(segment => segment is PropertySegment).Count();
        var containerPath = dynamicIndex < path.Depth ? new LogicalPath(path.Segments.Take(dynamicIndex).ToArray()) : path;
        var target = ResolveNodeByPathOrNearestAncestor(root, containerPath);
        if (target is null)
        {
            return false;
        }

        _selectedNode = ResolveDisplaySectionForTarget(root, target) ?? root;
        _highlightedPath = path.Depth == 0 ? null : path;
        _highlightedRowPath = path.Depth == 0 ? null : target.RelativePath;
        return true;
    }

    private static ConfigurationNodeDefinition? ResolveDisplaySectionForTarget(
        ConfigurationNodeDefinition root,
        ConfigurationNodeDefinition target)
    {
        if (target.RelativePath.Depth == 0 || !IsSimpleEditableNode(target))
        {
            return target;
        }

        for (var depth = target.RelativePath.Depth - 1; depth >= 0; depth--)
        {
            var candidatePath = new LogicalPath(target.RelativePath.Segments.Take(depth).ToArray());
            var candidate = ResolveNodeByPath(root, candidatePath);
            if (candidate is not null && !IsSimpleEditableNode(candidate))
            {
                return candidate;
            }
        }

        return root;
    }

    private static ConfigurationNodeDefinition? ResolveNodeByPathOrNearestAncestor(ConfigurationNodeDefinition? root, LogicalPath path)
    {
        if (root is null)
        {
            return null;
        }

        for (var depth = path.Depth; depth >= 0; depth--)
        {
            var candidatePath = new LogicalPath(path.Segments.Take(depth).ToArray());
            var candidate = ResolveNodeByPath(root, candidatePath);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return root;
    }

    private void ShowJumpFailure(string? failureMessage)
    {
        if (!string.IsNullOrWhiteSpace(failureMessage))
        {
            Snackbar.Add(failureMessage, Severity.Error);
        }
    }

    private sealed record ConfigurationSectionItem(
        ConfigurationNodeDefinition Node,
        string Title,
        string? Description,
        string PathLabel,
        string Icon,
        int ScalarCount);
}
