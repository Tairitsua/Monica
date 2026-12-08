using Monica.Core.Results;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.Modules;
using Monica.StateStore.Models;
using Monica.StateStore.UI.Localization;
using Monica.StateStore.UI.Models;
using Monica.StateStore.UI.Support;
using Monica.UI.Shared.Components.Visual;
using System.Text;
using MudBlazor;

namespace Monica.StateStore.UI.UIStateStore.Components;

public partial class StateStoreKeyExplorer
{
    [Parameter, EditorRequired] public StateStoreInventory Inventory { get; set; } = null!;
    [Parameter, EditorRequired] public ModuleStateStoreUIOption Options { get; set; } = null!;
    [Parameter, EditorRequired] public StateStoreBrowserRoute Route { get; set; } = null!;

    private readonly HashSet<string> selectedKeyNames = new(StringComparer.Ordinal);
    private readonly List<Task> _operations = [];
    private readonly List<CancellationTokenSource> _retiredScopes = [];
    private readonly List<IDialogReference> _dialogs = [];
    private readonly Dictionary<(long Provider, long Result, long Selection, string Key), Task<bool>> _loads = [];
    private readonly string _visit = "state-store-" + Guid.NewGuid().ToString("N");
    private readonly DialogOptions _confirmationOptions = new() { FullWidth = true, MaxWidth = MaxWidth.Small, CloseOnEscapeKey = true };
    private CancellationTokenSource _providerCancellation = new();
    private CancellationTokenSource _queryCancellation = new();
    private CancellationTokenSource _selectionCancellation = new();
    private StateStoreProviderInfo? selectedProvider;
    private StateStoreKeyInfo? selectedKey;
    private StateStoreKeyBrowseResult? browseResult;
    private List<StateStoreKeyInfo> keys = [];
    private EStateStoreKeySearchMode searchMode = EStateStoreKeySearchMode.Auto;
    private string searchQuery = string.Empty;
    private string? browseError, loadingKeyName;
    private bool isSearching, _isMutating, _viewValue, isDisposed;
    private long _providerGeneration, _queryGeneration, _resultGeneration, _selectionGeneration, _mutationGeneration, _focusVersion;
    private ElementReference _workspace;
    private Task<IJSObjectReference>? _moduleImport;
    private Task? _retirement;
    private Reveal? _pendingReveal, _pendingBack;
    private Confirmation? _confirmation;
    private bool _treeView, _showDetail, _expanded;
    private BrowseInput? _desiredQuery;
    private string? _routeSelection;

    protected override Task OnParametersSetAsync() => Track(ApplyRouteAsync);

    private async Task ApplyRouteAsync()
    {
        var provider = Inventory.Resolve(Route.Provider);
        if (provider?.UniqueId != selectedProvider?.UniqueId) ChangeProvider(provider);
        else selectedProvider = provider;
        if (provider is null) return;

        _treeView = Route.View == "tree";
        var mode = NormalizeSearchMode(provider, Route.Mode switch
        {
            "exact" => EStateStoreKeySearchMode.ExactKey,
            "scan" => EStateStoreKeySearchMode.PatternScan,
            _ => provider.DefaultSearchMode
        });
        var query = StateStoreUi.Optional(Route.Query);
        if (query is null && mode == EStateStoreKeySearchMode.PatternScan && Options.AutoScanOnOpen)
            query = StateStoreUi.Optional(Options.DefaultScanPattern);
        else if (query is null && mode == EStateStoreKeySearchMode.ExactKey)
            query = StateStoreUi.Optional(Route.Key);

        var requested = new BrowseInput(query, mode);
        if (_desiredQuery != requested)
        {
            _desiredQuery = requested;
            searchMode = mode;
            searchQuery = query ?? (mode == EStateStoreKeySearchMode.PatternScan ? Options.DefaultScanPattern : string.Empty);
            if (query is null) ClearResults();
            else await SearchCoreAsync(requested);
        }
        else if (!isSearching && _routeSelection != Route.Key)
        {
            await BindSelectionAsync();
        }
    }

    private Task SelectProviderIdentity(string identity)
    {
        if (!isDisposed && (Route.Provider != identity || selectedProvider?.UniqueId != identity))
        {
            Navigate(false, ("provider", identity), ("q", null), ("mode", null), ("key", null),
                ("ns", null), ("filter", null), ("inspect", null), ("tab", null));
        }

        return Task.CompletedTask;
    }

    private void ChangeProvider(StateStoreProviderInfo? provider)
    {
        if (isDisposed || selectedProvider?.UniqueId == provider?.UniqueId) return;
        CancelFocusIntent();
        var cleanupErrors = new List<Exception>();
        // Retire the identity before cancellation callbacks can re-enter this owner.
        _providerGeneration++; _queryGeneration++; _resultGeneration++; _selectionGeneration++; _mutationGeneration++;
        try { _providerCancellation.Cancel(); }
        catch (Exception error) { cleanupErrors.Add(error); }
        _retiredScopes.Add(_providerCancellation);
        _providerCancellation = new();
        RenewCancellation(ref _queryCancellation, _providerCancellation.Token, cleanupErrors);
        RenewCancellation(ref _selectionCancellation, _queryCancellation.Token, cleanupErrors);
        foreach (var dialog in _dialogs.ToArray()) CloseOwnedDialog(dialog, cleanupErrors);
        CompleteConfirmation(false);
        selectedProvider = provider;
        browseResult = null; selectedKey = null; keys = []; selectedKeyNames.Clear();
        browseError = null; loadingKeyName = null; isSearching = false; _isMutating = false;
        _pendingReveal = null; _viewValue = false;
        _showDetail = false; _expanded = false; _desiredQuery = null; _routeSelection = null;

        searchMode = provider is null ? EStateStoreKeySearchMode.Auto : NormalizeSearchMode(provider, provider.DefaultSearchMode);
        searchQuery = searchMode == EStateStoreKeySearchMode.PatternScan ? Options.DefaultScanPattern : string.Empty;
        if (cleanupErrors.Count > 0)
            browseError = L["KeyExplorer:Messages:ProviderSwitchCleanupFailed", new AggregateException(cleanupErrors).Message];
    }
    private void RenewCancellation(ref CancellationTokenSource cancellation, CancellationToken parent, List<Exception>? errors = null)
    {
        var previous = cancellation;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(parent);
        _retiredScopes.Add(previous);
        try { previous.Cancel(); }
        catch (Exception error) when (errors is not null) { errors.Add(error); }
    }
    private static void CloseOwnedDialog(IDialogReference dialog, List<Exception> errors)
    {
        try { dialog.Close(DialogResult.Cancel()); }
        catch (Exception error)
        {
            errors.Add(error);
            try { dialog.Dismiss(DialogResult.Cancel()); }
            catch (Exception dismissalError) { errors.Add(dismissalError); }
        }
    }
    private Scope CaptureScope() => new(_providerGeneration, selectedProvider!.UniqueId, selectedProvider.ServiceKey, _providerCancellation.Token);
    private bool Current(Scope scope) => !isDisposed && !scope.Token.IsCancellationRequested
        && scope.Generation == _providerGeneration && scope.Identity == selectedProvider?.UniqueId && scope.ServiceKey == selectedProvider?.ServiceKey;
    private Task Track(Func<Task> action)
    {
        if (isDisposed) return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _operations.Add(completion.Task);
        _ = CompleteOperationAsync();
        return completion.Task;
        async Task CompleteOperationAsync()
        {
            await CompleteTrackedAsync(action, completion);
            _operations.Remove(completion.Task);
        }
    }
    private static async Task CompleteTrackedAsync(Func<Task> action, TaskCompletionSource completion)
    {
        try { await action(); completion.TrySetResult(); }
        catch (Exception error) { completion.TrySetException(error); }
    }
    private void CancelFocusIntent() { _focusVersion++; _pendingReveal = null; _pendingBack = null; }
    private void ChangeQuery(string value) { CancelFocusIntent(); searchQuery = value; }
    private void SetSearchMode(EStateStoreKeySearchMode mode)
    {
        if (selectedProvider is null || isDisposed) return;
        CancelFocusIntent();
        var defaultBefore = searchMode == EStateStoreKeySearchMode.PatternScan ? Options.DefaultScanPattern : string.Empty;
        searchMode = NormalizeSearchMode(selectedProvider, mode);
        if (string.IsNullOrWhiteSpace(searchQuery) || searchQuery == defaultBefore)
            searchQuery = searchMode == EStateStoreKeySearchMode.PatternScan ? Options.DefaultScanPattern : string.Empty;
    }
    private Task SearchKeysAsync() => CanSearch() ? SubmitAsync(searchQuery, searchMode) : Task.CompletedTask;
    private Task DrillAsync(string pattern) => SubmitAsync(pattern, EStateStoreKeySearchMode.PatternScan);
    private Task LookupSelectionAsync() => Route.Key is { } key ? SubmitAsync(key, EStateStoreKeySearchMode.ExactKey) : Task.CompletedTask;

    private Task SubmitAsync(string query, EStateStoreKeySearchMode mode)
    {
        if (selectedProvider is null || isDisposed || string.IsNullOrWhiteSpace(query)) return Task.CompletedTask;
        var modeParameter = mode == EStateStoreKeySearchMode.PatternScan ? "scan" : "exact";
        var submitted = mode == EStateStoreKeySearchMode.PatternScan ? query.Trim() : query;
        var uri = RouteUri(("q", submitted), ("mode", modeParameter), ("key", null), ("ns", null), ("filter", null));
        if (uri == Navigation.Uri) return RetrySearchAsync();

        _desiredQuery = null;
        Navigation.NavigateTo(uri, replace: true);
        return Task.CompletedTask;
    }

    private Task RetrySearchAsync() => _desiredQuery is { Query: not null } desired
        ? Track(() => SearchCoreAsync(desired)) : Task.CompletedTask;

    private void ClearResults()
    {
        _queryGeneration++; _resultGeneration++; _selectionGeneration++;
        CancelFocusIntent();
        RenewCancellation(ref _queryCancellation, _providerCancellation.Token);
        RenewCancellation(ref _selectionCancellation, _queryCancellation.Token);
        browseError = null; loadingKeyName = null; isSearching = false; _showDetail = false;
        browseResult = null; keys = []; selectedKey = null; selectedKeyNames.Clear();
    }

    private async Task SearchCoreAsync(BrowseInput input)
    {
        if (selectedProvider is null || isDisposed || input.Query is null) return;
        CancelFocusIntent();
        var scope = CaptureScope();
        var generation = ++_queryGeneration;
        RenewCancellation(ref _queryCancellation, scope.Token);
        RenewCancellation(ref _selectionCancellation, _queryCancellation.Token);
        var queryToken = _queryCancellation.Token;
        var request = new StateStoreKeyBrowseRequest { Query = input.Query, SearchMode = input.Mode, Limit = Options.MaxKeysPerPage };
        isSearching = true; browseError = null; loadingKeyName = null; _viewValue = false;
        _resultGeneration++; _selectionGeneration++;
        RequestRender();
        try
        {
            var result = await StateStoreService.SearchKeysAsync(scope.ServiceKey, request, queryToken);
            if (!Current(scope) || generation != _queryGeneration) return;
            if (result.IsFailure() || result.Data is not { } data)
            {
                browseError = L["Evidence:SearchFailedBody"];
                return;
            }

            selectedKey = null;
            selectedKeyNames.Clear();
            keys = data.Items.Select(Copy).ToList();
            browseResult = data with { Items = keys };
            await BindSelectionAsync();
        }
        catch (OperationCanceledException) when (!Current(scope) || queryToken.IsCancellationRequested) { }
        finally
        {
            if (Current(scope) && generation == _queryGeneration)
            {
                isSearching = false;
                RequestRender();
            }
        }
    }

    private Task BindSelectionAsync()
    {
        _routeSelection = Route.Key;
        _showDetail = Route.Key is not null;
        if (browseResult is null) return Task.CompletedTask;

        var key = Route.Key is { } name ? keys.FirstOrDefault(item => item.Key == name) : keys.FirstOrDefault();
        if (key is null)
        {
            selectedKey = null;
            return Task.CompletedTask;
        }

        return SelectCoreAsync(key, Route.Key is not null);
    }

    private Task SelectKeyManual(StateStoreKeyInfo item)
    {
        if (Route.Key != item.Key) Navigate(false, ("key", item.Key));
        else return Track(() => SelectCoreAsync(item, true));
        return Task.CompletedTask;
    }

    private async Task SelectCoreAsync(StateStoreKeyInfo key, bool manual)
    {
        if (selectedProvider is null || !keys.Contains(key)) return;
        CancelFocusIntent();
        var focus = _focusVersion;
        var scope = CaptureScope(); var result = _resultGeneration; var selection = ++_selectionGeneration;
        RenewCancellation(ref _selectionCancellation, _queryCancellation.Token);
        selectedKey = key; _viewValue = false; _pendingReveal = null; RequestRender();
        if (manual) _showDetail = true;
        await LoadCoreAsync(key, scope, result, selection);
        if (manual && Current(scope) && focus == _focusVersion && result == _resultGeneration && selection == _selectionGeneration && selectedKey?.Key == key.Key)
        { _pendingReveal = new(scope.Generation, result, selection, focus, key.Key); RequestRender(); }
    }
    private Task<bool> LoadCoreAsync(StateStoreKeyInfo key, Scope scope, long result, long selection, bool explicitLoad = false)
    {
        var identity = (scope.Generation, result, selection, key.Key);
        if (_loads.TryGetValue(identity, out var admitted)) return admitted;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _loads.Add(identity, completion.Task);
        _ = CompleteLoadAsync();
        return completion.Task;
        async Task CompleteLoadAsync()
        {
            try { completion.TrySetResult(await LoadOnceAsync(key, scope, result, selection, explicitLoad)); }
            catch (Exception error) { completion.TrySetException(error); }
            finally { _loads.Remove(identity); }
        }
    }
    private async Task<bool> LoadOnceAsync(StateStoreKeyInfo key, Scope scope, long result, long selection, bool explicitLoad)
    {
        if (!Current(scope) || result != _resultGeneration || !keys.Contains(key)) return false;
        // Automatic inline preview has its own feature gate; explicit View/Edit still load exact-key evidence.
        if (key.IsValueLoaded || !explicitLoad && selectedProvider?.SupportsValuePreview != true) return true;
        var loadToken = _selectionCancellation.Token;
        loadingKeyName = key.Key; RequestRender();
        try
        {
            var response = await StateStoreService.GetKeyAsync(scope.ServiceKey, key.Key, loadToken);
            if (!Current(scope) || result != _resultGeneration || selection != _selectionGeneration || !keys.Contains(key)) return false;
            var loaded = response.Data;
            if (response.IsSuccess() && loaded is not null) CopyInto(key, loaded);
            else { key.Error = L["Evidence:ReadFailedBody"]; key.IsValueLoaded = true; }
            if (key.ReadFailure is not null) selectedKeyNames.Remove(key.Key);
            return true;
        }
        catch (OperationCanceledException) when (!Current(scope) || loadToken.IsCancellationRequested) { return false; }
        finally
        {
            if (Current(scope) && result == _resultGeneration && selection == _selectionGeneration)
            { loadingKeyName = null; RequestRender(); }
        }
    }
    private void OpenProviderOptions(StateStoreProviderInfo provider) => Navigate(false, ("inspect", provider.UniqueId), ("tab", "options"));
    private void OpenSibling(StateStoreProviderInfo provider) => Navigate(false, ("inspect", provider.UniqueId), ("tab", null));
    private void CloseProviderOptions() => Navigate(true, ("inspect", null), ("tab", null));
    private void ChangeProviderTab(string? tab) => Navigate(true, ("tab", tab));
    private void OpenValueSheet() => _viewValue = true;
    private void CloseValueSheet() => _viewValue = false;

    private Task EditKeyAsync(StateStoreKeyInfo key) => Track(() => OpenEditorAsync(key, false));
    private async Task OpenEditorAsync(StateStoreKeyInfo key, bool readOnly)
    {
        if (selectedProvider is null || (readOnly ? !CanViewKeys() : !CanEditSelectedProviderKeys())) return;
        CancelFocusIntent();
        var scope = CaptureScope(); var result = _resultGeneration;
        if (!await LoadCoreAsync(key, scope, result, _selectionGeneration, explicitLoad: true) || !Current(scope) || result != _resultGeneration) return;
        if (!readOnly && (!key.IsValueLoaded || !string.IsNullOrWhiteSpace(key.Error))) return;
        var parameters = new DialogParameters<KeyEditorDialog>
        {
            { item => item.KeyInfo, Copy(key) }, { item => item.ServiceKey, scope.ServiceKey }, { item => item.ReadOnly, readOnly },
            { item => item.ScopeCancellationToken, scope.Token }, { item => item.Provider, selectedProvider },
            { item => item.OnSaved, EventCallback.Factory.Create<StateStoreKeyInfo>(this, updated => PublishSaved(scope, result, updated)) }
        };
        await ShowOwnedAsync<KeyEditorDialog>(scope, parameters, L[readOnly ? "KeyExplorer:Dialogs:ViewKeyTitle" : "KeyExplorer:Dialogs:EditKeyTitle"]);
    }
    internal Task OpenCreateKeyDialog() => OpenCreateAsync(null);

    private Task OpenCreateAsync(string? initialKey) => Track(async () =>

    {
        if (!CanCreateSelectedProviderKeys()) return;
        CancelFocusIntent();
        var scope = CaptureScope(); var result = _resultGeneration;
        var parameters = new DialogParameters<KeyCreateDialog>
        {
            { item => item.ServiceKey, scope.ServiceKey }, { item => item.ScopeCancellationToken, scope.Token },
            { item => item.InitialKey, initialKey }, { item => item.Provider, selectedProvider },
            { item => item.OnCreated, EventCallback.Factory.Create<StateStoreKeyInfo>(this, created => PublishCreated(scope, result, created)) }
        };
        await ShowOwnedAsync<KeyCreateDialog>(scope, parameters, L["KeyCreate:Dialogs:Title"]);
        if (Current(scope) && result != _resultGeneration && selectedKey is { } createdKey && browseResult?.Query == createdKey.Key)
        {
            // The compact layout hides the Create trigger. Reveal only after its dialog has retired.
            _pendingReveal = new(_providerGeneration, _resultGeneration, _selectionGeneration, _focusVersion, createdKey.Key);
            RequestRender();
        }
    });
    private async Task ShowOwnedAsync<T>(Scope scope, DialogParameters<T> parameters, string title) where T : IComponent
    {
        var dialog = await DialogService.ShowAsync<T>(title, parameters, new DialogOptions { MaxWidth = MaxWidth.False, CloseOnEscapeKey = true });
        var ownedComponent = dialog.Dialog as IAsyncDisposable;
        _dialogs.Add(dialog);
        try
        {
            if (!Current(scope)) dialog.Close(DialogResult.Cancel());
            await dialog.Result;
        }
        finally
        {
            try { if (ownedComponent is not null) await ownedComponent.DisposeAsync(); }
            finally { _dialogs.Remove(dialog); }
        }
    }
    private void PublishSaved(Scope scope, long result, StateStoreKeyInfo updated)
    {
        if (!Current(scope) || result != _resultGeneration) return;
        CancelFocusIntent();
        var existing = keys.FirstOrDefault(item => item.Key == updated.Key);
        if (existing is not null) CopyInto(existing, updated);
        if (selectedKey?.Key == updated.Key) selectedKey = existing ?? Copy(updated);
        Snackbar.Add(L["KeyExplorer:Messages:KeySaveSuccess"], Severity.Success); RequestRender();
    }
    private void PublishCreated(Scope scope, long result, StateStoreKeyInfo created)
    {
        if (!Current(scope) || result != _resultGeneration) return;
        CancelFocusIntent();
        _queryGeneration++; _resultGeneration++; _selectionGeneration++; _pendingReveal = null; isSearching = false; loadingKeyName = null;
        var copy = Copy(created); searchMode = NormalizeSearchMode(selectedProvider!, EStateStoreKeySearchMode.ExactKey); searchQuery = copy.Key;
        keys = [copy]; selectedKey = copy; selectedKeyNames.Clear(); browseError = null;
        browseResult = new() { Query = copy.Key, AppliedMode = searchMode, Items = keys, TotalCount = 1 };
        _desiredQuery = new(copy.Key, searchMode);
        _routeSelection = copy.Key;
        _showDetail = true;
        Navigate(true, ("q", copy.Key), ("mode", "exact"), ("key", copy.Key), ("ns", null), ("filter", null));

        Snackbar.Add(L["KeyExplorer:Messages:KeyCreateSuccess"], Severity.Success); RequestRender();
    }
    private Task ReloadSelectedKeyAsync() => Track(async () =>
    {
        if (selectedKey is null || selectedProvider is null) return;
        CancelFocusIntent();
        var key = selectedKey; key.IsValueLoaded = false;
        var scope = CaptureScope(); var result = _resultGeneration; var selection = ++_selectionGeneration;
        RenewCancellation(ref _selectionCancellation, _queryCancellation.Token);
        await LoadCoreAsync(key, scope, result, selection);
    });
    private Task DeleteKeyAsync(StateStoreKeyInfo key) => Track(() => DeleteCoreAsync([key.Key], key.ETag, false));
    private Task DeleteSelectedKeysAsync() => Track(() => DeleteCoreAsync(selectedKeyNames.Order(StringComparer.Ordinal).ToArray(), null, true));
    private async Task DeleteCoreAsync(string[] names, string? etag, bool batch)
    {
        if (_isMutating || selectedProvider is null || names.Length == 0 || !(batch ? CanShowRowSelection() : CanDeleteSelectedProviderKey())) return;
        CancelFocusIntent();
        var scope = CaptureScope(); var result = _resultGeneration; var mutation = ++_mutationGeneration;
        _isMutating = true;
        try
        {
            var confirmed = await ConfirmAsync(batch, names, GetProviderCaption(selectedProvider));
            if (!confirmed || !Current(scope) || result != _resultGeneration || !(batch ? CanShowRowSelection() : CanDeleteSelectedProviderKey())) return;
            var response = batch ? await StateStoreService.DeleteKeysAsync(scope.ServiceKey, names, scope.Token)
                : await StateStoreService.DeleteKeyAsync(scope.ServiceKey, names[0], etag, scope.Token);
            if (!Current(scope) || result != _resultGeneration) return;
            var error = response;
            if (response.IsFailure()) { Snackbar.Add(L["KeyExplorer:Messages:KeyDeleteFailed", error.Message ?? string.Empty], Severity.Error); return; }
            var captured = names.ToHashSet(StringComparer.Ordinal); var removed = keys.RemoveAll(item => captured.Contains(item.Key));
            selectedKeyNames.ExceptWith(captured);
            var accepted = browseResult!;
            var remaining = Math.Max(0, accepted.TotalCount - removed);
            browseResult = accepted with
            {
                Items = keys.ToList(), TotalCount = remaining, HasMore = remaining > keys.Count,
                Outcome = accepted.AppliedMode == EStateStoreKeySearchMode.ExactKey && keys.Count == 0
                    ? EStateStoreKeyBrowseOutcome.Missing : accepted.Outcome
            };
            if (selectedKey is not null && captured.Contains(selectedKey.Key))
            {
                selectedKey = null;
                _routeSelection = null;
                _showDetail = false;
                Navigate(true, ("key", null));
                if (keys.Count > 0) await SelectCoreAsync(keys[0], false);
            }

            if (Current(scope) && result == _resultGeneration) { Snackbar.Add(response.Message ?? L["KeyExplorer:Messages:KeyDeleteSuccess"], Severity.Success); RequestRender(); }
        }
        finally { if (Current(scope) && mutation == _mutationGeneration) { _isMutating = false; RequestRender(); } }
    }
    private Task<bool> ConfirmAsync(bool batch, string[] names, string provider)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _confirmation = new(L[batch ? "KeyExplorer:Dialogs:BatchDeleteTitle" : "KeyExplorer:Dialogs:DeleteKeyTitle"],
            batch ? L["KeyExplorer:Dialogs:BatchDeleteMessage", names.Length] : L["KeyExplorer:Dialogs:DeleteKeyMessage", names[0]],
            L[batch ? "KeyExplorer:Dialogs:BatchDeleteConfirm" : "KeyExplorer:Dialogs:DeleteKeyConfirm"], provider, names, completion);
        RequestRender(); return completion.Task;
    }
    private void CompleteConfirmation(bool confirmed) { var current = _confirmation; _confirmation = null; current?.Completion.TrySetResult(confirmed); RequestRender(); }
    private Task OnConfirmationVisibilityChanged(bool visible) { if (!visible) CompleteConfirmation(false); return Task.CompletedTask; }
    private void ToggleKeySelection(StateStoreKeyInfo key, bool selected) { if (selected) selectedKeyNames.Add(key.Key); else selectedKeyNames.Remove(key.Key); }
    private IReadOnlyList<StateStoreKeyInfo> VisibleKeys => keys.Where(item =>
        (Route.Namespace is null || StateStoreUi.SplitKey(item.Key).Prefix == Route.Namespace)
        && (string.IsNullOrWhiteSpace(Route.Filter) || item.Key.Contains(Route.Filter, StringComparison.OrdinalIgnoreCase))).ToArray();

    private IEnumerable<string> QuickPatterns => new[] { Options.DefaultScanPattern }
        .Concat(keys.Select(item => StateStoreUi.SplitKey(item.Key).Prefix).Where(prefix => prefix.Length != 0)
            .Distinct(StringComparer.Ordinal).Take(4).Select(PrefixGlob)).Distinct(StringComparer.Ordinal);

    private bool AllVisibleSelected
    {
        get
        {
            var eligible = VisibleKeys.Where(item => item.ReadFailure is null).ToArray();
            return eligible.Length > 0 && eligible.All(item => selectedKeyNames.Contains(item.Key));
        }
    }

    private bool DraftDiffers => browseResult is { } accepted && (accepted.Query != searchQuery || accepted.AppliedMode != searchMode);
    private bool MissingSelection => Route.Key is not null && selectedKey is null;

    private void CheckVisible(ChangeEventArgs args)
    {
        var eligible = VisibleKeys.Where(item => item.ReadFailure is null).Select(item => item.Key);
        if (args.Value is true) selectedKeyNames.UnionWith(eligible);
        else selectedKeyNames.ExceptWith(eligible);
    }

    private void ClearChecked() => selectedKeyNames.Clear();
    private void SetPatternScan() => SetSearchMode(EStateStoreKeySearchMode.PatternScan);
    private void SetExactLookup() => SetSearchMode(EStateStoreKeySearchMode.ExactKey);

    private void ResetDraft()
    {
        if (browseResult is not { } accepted) return;
        searchQuery = accepted.Query;
        searchMode = accepted.AppliedMode;
    }

    private void OnDraftInput(ChangeEventArgs args) => ChangeQuery(args.Value?.ToString() ?? string.Empty);
    private void SetLocalFilter(ChangeEventArgs args) => Navigate(true, ("filter", StateStoreUi.Optional(args.Value?.ToString())));
    private void SelectNamespace(string? value) => Navigate(true, ("ns", value));
    private void ShowList() => Navigate(true, ("view", null));
    private void ShowTree() => Navigate(true, ("view", "tree"));
    private void ToggleExpanded() => _expanded = !_expanded;
    private void Navigate(bool replace, params (string Key, object? Value)[] values) =>
        Navigation.NavigateTo(RouteUri(values), replace: replace);

    private string RouteUri(params (string Key, object? Value)[] values) =>
        Navigation.GetUriWithQueryParameters(values.ToDictionary(value => value.Key, value => value.Value));

    private static string Bool(bool value) => value ? "true" : "false";

    internal static string PrefixGlob(string prefix) => prefix.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("*", "\\*", StringComparison.Ordinal).Replace("?", "\\?", StringComparison.Ordinal)
        .Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal) + ":*";

    protected override Task OnAfterRenderAsync(bool firstRender) => Track(async () =>
    {
        _moduleImport ??= JS.InvokeAsync<IJSObjectReference>("import", "./_content/Monica.StateStore.UI/UIStateStore/state-workspace.js").AsTask();
        try
        {
            var module = await _moduleImport;
            if (isDisposed) return;
            if (firstRender) await module.InvokeVoidAsync("observe", _workspace, _visit);
            await module.InvokeVoidAsync("sync", _workspace, _visit);
            if (_pendingBack is { } back)
            {
                _pendingBack = null;
                if (!isDisposed && back.Provider == _providerGeneration && back.Result == _resultGeneration && back.Selection == _selectionGeneration && back.Focus == _focusVersion && !_showDetail)
                    await module.InvokeVoidAsync("back", _workspace, _visit, back.Provider, back.Result, back.Selection, back.Focus, back.Key);
            }
            if (_pendingReveal is { } reveal)
            {
                _pendingReveal = null;
                if (!isDisposed && reveal.Provider == _providerGeneration && reveal.Result == _resultGeneration && reveal.Selection == _selectionGeneration && reveal.Focus == _focusVersion && _showDetail)
                    await module.InvokeVoidAsync("reveal", _workspace, _visit, reveal.Provider, reveal.Result, reveal.Selection, reveal.Focus, reveal.Key);
            }
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) when (isDisposed) { }
    });
    private Task BackToKeysAsync()
    {
        if (!isDisposed)
        {
            CancelFocusIntent();
            _showDetail = false; _expanded = false;
            if (selectedKey is not null)
                _pendingBack = new(_providerGeneration, _resultGeneration, _selectionGeneration, _focusVersion, selectedKey.Key);
            else if (Route.Key is not null)
                Navigate(true, ("key", null));
            RequestRender();
        }
        return Task.CompletedTask;
    }

    private void RequestRender() { if (!isDisposed) StateHasChanged(); }

    public ValueTask DisposeAsync()
    {
        if (_retirement is not null) return new(_retirement);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _retirement = completion.Task;
        _ = CompleteTrackedAsync(RetireAsync, completion);
        return new(_retirement);
    }
    private async Task RetireAsync()
    {
        isDisposed = true; CancelFocusIntent();
        var errors = new List<Exception>();
        foreach (var cancellation in new[] { _providerCancellation, _queryCancellation, _selectionCancellation })
        {
            try { cancellation.Cancel(); }
            catch (Exception error) { errors.Add(error); }
        }
        _confirmation?.Completion.TrySetResult(false); _confirmation = null;
        foreach (var dialog in _dialogs.ToArray()) CloseOwnedDialog(dialog, errors);
        if (_moduleImport is not null)
        {
            try { await (await _moduleImport).InvokeVoidAsync("stop", _workspace, _visit); }
            catch (JSDisconnectedException) { } catch (TaskCanceledException) { }
            catch (Exception error) { errors.Add(error); }
        }
        try { await Task.WhenAll(_operations.ToArray()); }
        catch (Exception error) { errors.Add(error); }
        if (_moduleImport is not null)
        {
            try { await (await _moduleImport).DisposeAsync(); }
            catch (JSDisconnectedException) { } catch (TaskCanceledException) { }
            catch (Exception error) { errors.Add(error); }
        }
        _providerCancellation.Dispose(); _queryCancellation.Dispose(); _selectionCancellation.Dispose();
        foreach (var cancellation in _retiredScopes) cancellation.Dispose();
        if (errors.Count > 0) throw new AggregateException(errors);
    }

    private bool CanSearch() => !isDisposed && selectedProvider is not null && !isSearching && !string.IsNullOrWhiteSpace(searchQuery);
    private bool CanViewKeys() => selectedProvider?.SupportsExactLookup == true;
    private bool CanCreateSelectedProviderKeys() => !isDisposed && Options.AllowKeyCreation && selectedProvider?.SupportsKeyCreation == true;
    private bool CanEditSelectedProviderKeys() => !isDisposed && Options.AllowKeyEditing && selectedProvider?.SupportsKeyUpdate == true;
    private bool CanDeleteSelectedProviderKey() => !isDisposed && Options.AllowKeyDeletion && selectedProvider?.SupportsKeyDeletion == true;
    private bool CanShowRowSelection() => Options.AllowKeyDeletion && selectedProvider?.SupportsBulkDelete == true;
    private bool IsSearchMode(EStateStoreKeySearchMode mode) => searchMode == mode;
    private string GetProviderCaption(StateStoreProviderInfo provider) => L.GetProviderDisplayName(provider) + " · " + L.GetProviderTypeText(provider.ProviderType);
    private string GetSearchLabel() => L[searchMode == EStateStoreKeySearchMode.PatternScan ? "KeyExplorer:Labels:KeyPattern" : "KeyExplorer:Labels:KeyName"];
    private string GetSearchPlaceholder() => L[searchMode == EStateStoreKeySearchMode.PatternScan ? "KeyExplorer:Placeholders:PatternSearch" : "KeyExplorer:Placeholders:FullKeyName"];
    private string GetSearchActionText() => L[searchMode == EStateStoreKeySearchMode.PatternScan ? "KeyExplorer:Actions:Scan" : "KeyExplorer:Actions:Query"];
    private string GetTtlText(StateStoreKeyInfo key)
    {
        if (key.TTLStatus != EStateStoreKeyTtlStatus.Expiring)
            return L[key.TTLStatus switch
            {
                EStateStoreKeyTtlStatus.Permanent => "KeyExplorer:Detail:TTLPermanent",
                EStateStoreKeyTtlStatus.Unsupported => "KeyExplorer:Detail:TTLUnavailable",
                _ => "KeyExplorer:Detail:TTLUnknown"
            }];

        var time = key.TTL.GetValueOrDefault();
        if (time.Days > 0) return L["Evidence:TtlDays", time.Days, time.Hours, time.Minutes];
        if (time.Hours > 0) return L["Evidence:TtlHours", time.Hours, time.Minutes];
        return time.Minutes > 0 ? L["Evidence:TtlMinutes", time.Minutes, time.Seconds] : L["Evidence:TtlSeconds", time.Seconds];
    }

    private static MoVisualRole TtlRole(StateStoreKeyInfo key) => key.TTLStatus == EStateStoreKeyTtlStatus.Expiring
        ? MoVisualRole.Info : MoVisualRole.Neutral;

    private string FormatBytes(string value) => L["Workbench:ByteSize", Encoding.UTF8.GetByteCount(value).ToString("N0")];
    private static EStateStoreKeySearchMode NormalizeSearchMode(StateStoreProviderInfo provider, EStateStoreKeySearchMode mode) =>
        mode == EStateStoreKeySearchMode.PatternScan && provider.SupportsKeyScanning ? mode
            : provider.SupportsExactLookup ? EStateStoreKeySearchMode.ExactKey : EStateStoreKeySearchMode.PatternScan;

    private static StateStoreKeyInfo Copy(StateStoreKeyInfo value)
    {
        var copy = new StateStoreKeyInfo { Key = value.Key };
        CopyInto(copy, value);
        return copy;
    }

    private static void CopyInto(StateStoreKeyInfo target, StateStoreKeyInfo source)
    {
        target.RawValue = source.RawValue;
        target.ETag = source.ETag;
        target.TTL = source.TTL;
        target.TTLStatus = source.TTLStatus;
        target.IsValueLoaded = source.IsValueLoaded;
        target.Error = source.Error;
        target.ReadFailure = source.ReadFailure;
        target.IsUnverifiedWrite = source.IsUnverifiedWrite;
    }

    private sealed record Scope(long Generation, string Identity, string? ServiceKey, CancellationToken Token);
    private sealed record Reveal(long Provider, long Result, long Selection, long Focus, string Key);
    private sealed record Confirmation(string Title, string Message, string ConfirmLabel, string Provider, string[] Keys, TaskCompletionSource<bool> Completion);
    private sealed record BrowseInput(string? Query, EStateStoreKeySearchMode Mode);
}
