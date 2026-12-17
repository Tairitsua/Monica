using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using Monica.Core.Localization.Models;
using Monica.Core.Results;
using Monica.Markdown.Facades;
using Monica.Markdown.Models;
using Monica.Markdown.UI.Localization;
using Monica.Markdown.UI.UIMarkdown.Dialogs;
using Monica.Markdown.UI.UIMarkdown.Interop;
using Monica.Markdown.UI.UIMarkdown.Models;
using Monica.Modules;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Shared.Components.Markdown;

namespace Monica.Markdown.UI.UIMarkdown.State;

/// <summary>
/// Creates markdown viewer state whose asynchronous lifetime is owned by the rendering page.
/// </summary>
internal sealed class MarkdownViewerPageStateFactory(
    MarkdownFacade markdownFacade,
    MoDialogs dialogService,
    NavigationManager navigationManager,
    MoNotifications notifications,
    IJSRuntime jsRuntime,
    IStringLocalizer<MarkdownResource> localizer,
    LocalizationProfile localizationProfile,
    UIBrowserLifetime browser)
{
    /// <summary>
    /// Creates and attaches a state instance to its owning component.
    /// </summary>
    internal MarkdownViewerPageState Create(Func<Task> renderRequestedAsync)
    {
        var state = new MarkdownViewerPageState(
            markdownFacade,
            dialogService,
            navigationManager,
            notifications,
            jsRuntime,
            localizer,
            localizationProfile);

        state.Attach(renderRequestedAsync, browser);
        return state;
    }
}

/// <summary>
/// Owns the transient UI state and page orchestration for the markdown viewer route.
/// </summary>
internal sealed class MarkdownViewerPageState(
    MarkdownFacade markdownFacade,
    MoDialogs dialogService,
    NavigationManager navigationManager,
    MoNotifications notifications,
    IJSRuntime jsRuntime,
    IStringLocalizer<MarkdownResource> localizer,
    LocalizationProfile localizationProfile)
    : IAsyncDisposable
{
    private readonly OperationLifetime _operations = new();
    private readonly TaskCompletionSource _groupsReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _locationOperationsLock = new();
    private readonly TaskCompletionSource _disposedCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly LocalizationProfile _localizationProfile = localizationProfile;

    private Func<Task>? _renderRequestedAsync;
    private bool _isAttached;
    private MarkdownViewerInteropSession? _interopSession;
    private MarkdownViewerDialogSession? _dialogs;
    private CancellationTokenSource? _activeLocationCancellation;
    private Task? _initializationTask;
    private bool _pendingHeadingTrackerRefresh;
    private bool _pendingScrollToTop;
    private PendingSearchNavigation? _pendingSearchNavigation;
    private string? _routeAnchor;
    private string? _searchAnchor;
    private DocumentRevealRequest? _pendingDocumentReveal;
    private bool _pendingSearchHighlightClear;
    private string? _currentTreeCulture;
    private long _catalogReadVersion;
    private long _locationVersion;
    private bool _ownerObserved;
    private double _ownerWidth;
    private double _ownerHeight;
    private bool _wideSidebarVisible = true;
    private bool _wideOutlineVisible = true;
    private int _disposeRequested;

    /// <summary>
    /// Whether the page is loading its document groups.
    /// </summary>
    public bool IsLoading { get; private set; } = true;

    /// <summary>
    /// Whether the current document content is loading.
    /// </summary>
    public bool IsContentLoading { get; private set; }

    public bool IsTreeLoading { get; private set; }
    public bool IsRescanning { get; private set; }
    public bool IsStale { get; private set; }
    public DateTimeOffset? CapturedAt { get; private set; }
    public MarkdownLibrarySummary? Summary { get; private set; }
    public bool IsAtlas { get; private set; }
    public string? TreeFilter { get; private set; }
    public string? UnknownDocumentPath { get; private set; }
    public string? SearchHit { get; private set; }
    public bool? SearchHitFound { get; private set; }
    public IReadOnlyList<MarkdownDocument> Chapters { get; private set; } = [];

    /// <summary>
    /// Whether the sidebar is visible.
    /// </summary>
    public bool ShowSidebar { get; private set; }

    /// <summary>
    /// Whether the table of contents rail is visible.
    /// </summary>
    public bool ShowTableOfContents { get; private set; }

    /// <summary>Whether the measured workspace has room for a persistent library rail.</summary>
    public bool CanPinSidebar => Groups is { Count: > 0 } && _ownerObserved && _ownerWidth >= 760 && _ownerHeight >= 560;

    /// <summary>Whether the measured workspace has room for a persistent outline with actual headings.</summary>
    public bool CanPinOutline => Groups is { Count: > 0 } && _ownerObserved && _ownerWidth >= 1020 && _ownerHeight >= 560
                                 && HasOutline;

    /// <summary>Whether library visibility represents a temporary native drawer.</summary>
    public bool IsSidebarTemporary => !CanPinSidebar;

    /// <summary>Whether outline visibility represents a temporary native drawer.</summary>
    public bool IsOutlineTemporary => !CanPinOutline;

    /// <summary>The last catalog load failure, distinct from a successfully empty catalog.</summary>
    public string? CatalogError { get; private set; }

    /// <summary>The last active-tree load failure, distinct from an empty tree.</summary>
    public string? TreeError { get; private set; }

    /// <summary>The last selected-document load failure, distinct from an empty markdown file.</summary>
    public string? ContentError { get; private set; }

    /// <summary>
    /// All registered markdown groups.
    /// </summary>
    public List<MarkdownDocumentGroup>? Groups { get; private set; }

    /// <summary>
    /// The currently selected group key.
    /// </summary>
    public string? SelectedGroupKey { get; private set; }

    /// <summary>
    /// The currently selected document culture.
    /// </summary>
    public string? SelectedCulture { get; private set; }

    /// <summary>
    /// The loaded tree for the active group.
    /// </summary>
    public MarkdownDocumentNode? CurrentTree { get; private set; }

    /// <summary>
    /// The currently selected document.
    /// </summary>
    public MarkdownDocument? SelectedDocument { get; private set; }

    /// <summary>
    /// The raw markdown content of the selected document.
    /// </summary>
    public string? DocumentContent { get; private set; }

    /// <summary>
    /// The headings reported by the markdown renderer.
    /// </summary>
    public IReadOnlyList<MoMarkdownHeading> DocumentHeadings { get; private set; } = [];
    public bool HasOutline => DocumentHeadings.Any(static heading => heading.Level <= 3);

    /// <summary>
    /// The current anchor id reflected by navigation or heading observation.
    /// </summary>
    public string? CurrentAnchorId { get; private set; }

    /// <summary>
    /// Persistent state describing a document missing from the selected language.
    /// </summary>
    public MarkdownMissingTranslationState? MissingTranslation { get; private set; }

    /// <summary>
    /// The active group resolved from the current selection.
    /// </summary>
    public MarkdownDocumentGroup? CurrentGroup =>
        Groups?.FirstOrDefault(group => string.Equals(group.Key, SelectedGroupKey, StringComparison.Ordinal));

    /// <summary>
    /// The resolved active language within the current group.
    /// </summary>
    public MarkdownDocumentLanguage? CurrentLanguage =>
        CurrentGroup?.ResolveLanguage(SelectedCulture);

    /// <summary>
    /// Languages available for the current group.
    /// </summary>
    public IReadOnlyList<MarkdownDocumentLanguage> CurrentLanguages =>
        CurrentGroup?.Languages ?? Array.Empty<MarkdownDocumentLanguage>();

    /// <summary>
    /// Whether the current group should expose the language switcher.
    /// </summary>
    public bool ShowLanguageSwitcher =>
        CurrentGroup is { IsMultilingual: true, HasConfigurationError: false } group && group.Languages.Count > 1;

    /// <summary>
    /// Attaches the page render callback and starts observing navigation changes.
    /// </summary>
    public void Attach(Func<Task> renderRequestedAsync, UIBrowserLifetime browser)
    {
        ObjectDisposedException.ThrowIf(IsDisposeRequested, this);

        _renderRequestedAsync = renderRequestedAsync;

        if (_isAttached)
        {
            return;
        }

        navigationManager.LocationChanged += OnLocationChanged;
        _interopSession = new MarkdownViewerInteropSession(jsRuntime, browser, OnHashChangedAsync, OnViewportChangedAsync);
        _dialogs = new MarkdownViewerDialogSession(dialogService, PrepareDialogAsync);
        _isAttached = true;
    }

    /// <summary>
    /// Loads non-DOM page data and queues the current route through the navigation coordinator.
    /// </summary>
    public Task InitializeAsync()
    {
        if (IsDisposeRequested)
        {
            return Task.CompletedTask;
        }

        return _initializationTask ??= RunOperationAsync(InitializeCoreAsync);
    }

    /// <summary>
    /// Initializes and synchronizes DOM-bound behavior after the viewer has rendered.
    /// </summary>
    public Task HandleAfterRenderAsync(ElementReference viewerRoot, string modulePath) =>
        RunOperationAsync(_ => HandleAfterRenderCoreAsync(viewerRoot, modulePath));

    private async Task HandleAfterRenderCoreAsync(ElementReference viewerRoot, string modulePath)
    {
        if (IsDisposeRequested || _interopSession is not { } interop)
        {
            return;
        }

        if (!string.IsNullOrEmpty(viewerRoot.Id))
        {
            await interop.InitializeAsync(viewerRoot, modulePath);
            if (IsDisposeRequested) return;
        }

        if (_pendingScrollToTop)
        {
            _pendingScrollToTop = false;
            await interop.ScrollToTopAsync();
        }

        if (_pendingHeadingTrackerRefresh)
        {
            await RefreshHeadingTrackerAsync();
        }

        if (_pendingSearchHighlightClear)
        {
            await ClearRenderedSearchHitAsync();
        }

        if (_pendingSearchNavigation is not null && CanApplySearchNavigation(_pendingSearchNavigation))
        {
            await ApplySearchHitAsync(_pendingSearchNavigation);
        }
        if (_pendingDocumentReveal is { } reveal && CanRevealDocument(reveal))
        {
            _pendingDocumentReveal = null;
            var document = SelectedDocument!;
            await interop.RevealDocumentHeadingAsync(document.GroupKey, document.RelativePath, document.Culture);
        }
    }

    private async Task PrepareDialogAsync()
    {
        // Only the admitted dialog may remember focus or dismiss a temporary drawer.
        if (_interopSession is not { } interop) return;
        await interop.RememberDialogOpenerAsync();
        if (IsDisposeRequested) return;
        CloseTemporaryPanes();
        await NotifyStateChangedAsync();
    }

    /// <summary>
    /// Opens the knowledge base switcher dialog.
    /// </summary>
    public Task OpenGroupSwitcherAsync() => RunOperationAsync(_ => OpenGroupSwitcherCoreAsync());

    private async Task OpenGroupSwitcherCoreAsync()
    {
        if (IsDisposeRequested || Groups is not { Count: > 0 } groups)
        {
            return;
        }

        bool? refreshSucceeded = null;
        var parameters = new Dictionary<string, object?>
        {
            [nameof(DocumentGroupSwitcherDialog.Groups)] = groups,
            [nameof(DocumentGroupSwitcherDialog.SelectedGroupKey)] = SelectedGroupKey,
            [nameof(DocumentGroupSwitcherDialog.RefreshCompleted)] = EventCallback.Factory.Create<bool>(
                this, (Action<bool>)(result => refreshSucceeded = result))
        };

        var originVersion = _locationVersion;
        var originUri = navigationManager.Uri;
        var result = await _dialogs!.ShowAsync<DocumentGroupSwitcherDialog>(
            localizer["MarkdownViewer:Dialogs:SwitchKnowledgeBaseTitle"],
            parameters);

        if (IsDisposeRequested || result is null) return;
        await _interopSession!.RestoreDialogOpenerAsync(".doc-masthead-library");

        // The dialog may have refreshed even when it was canceled or selected the same group.
        // Its actual async work is drained before reading the catalog's new snapshot.
        var selectedGroupKey = originVersion == _locationVersion
            && result is { Accepted: true, Value: string key } ? key : null;
        if (refreshSucceeded == false)
        {
            IsStale = true;
            await NotifyStateChangedAsync();
        }
        else if (!IsStale || refreshSucceeded == true)
        {
            await ReloadAsync();
        }

        if (!IsDisposeRequested && selectedGroupKey is not null
            && string.Equals(originUri, navigationManager.Uri, StringComparison.Ordinal)
            && !string.Equals(selectedGroupKey, SelectedGroupKey, StringComparison.Ordinal))
            await OnGroupSelectedAsync(selectedGroupKey);
    }

    /// <summary>
    /// Opens the document search dialog.
    /// </summary>
    public Task OpenDocumentSearchAsync() => RunOperationAsync(_ => OpenDocumentSearchCoreAsync());

    private async Task OpenDocumentSearchCoreAsync()
    {
        if (IsDisposeRequested || Groups is not { Count: > 0 } groups)
        {
            return;
        }

        var parameters = new Dictionary<string, object?>
        {
            [nameof(DocumentSearchDialog.CurrentGroup)] = CurrentGroup,
            [nameof(DocumentSearchDialog.CurrentCulture)] = SelectedCulture,
            [nameof(DocumentSearchDialog.SearchableLibraryCount)] = groups.Count(static group => !group.HasConfigurationError)
        };

        var originCulture = SelectedCulture;
        var originVersion = _locationVersion;
        var result = await _dialogs!.ShowAsync<DocumentSearchDialog>(
            localizer["MarkdownViewer:Dialogs:Search:Title"],
            parameters);

        if (IsDisposeRequested || result is null) return;

        if (originVersion != _locationVersion
            || result is not { Accepted: true, Value: MarkdownSearchSelection selection })
        {
            await _interopSession!.RestoreDialogOpenerAsync("[data-markdown-search-trigger]");
            return;
        }

        await OpenSearchResultAsync(selection, originCulture);
    }

    /// <summary>Reads a fresh catalog snapshot and reloads the latest route even when its URL is unchanged.</summary>
    public Task ReloadAsync() => RunOperationAsync(async token =>
    {
        CancelActiveLocation();
        if (await LoadGroupsAsync(token))
        {
            _groupsReady.TrySetResult();
            await QueueLocation(MarkdownViewerLocation.FromAbsoluteUri(navigationManager.Uri), forceReload: true);
        }
    });

    /// <summary>Rescans the source, retaining the last accepted view when the scan fails.</summary>
    public Task RescanAsync() => RunOperationAsync(async token =>
    {
        if (IsRescanning) return;
        IsRescanning = true;
        await NotifyStateChangedAsync();

        try
        {
            token.ThrowIfCancellationRequested();
            var result = await markdownFacade.RefreshAllAsync();
            token.ThrowIfCancellationRequested();
            if (result.IsFailure())
            {
                IsStale = Groups is not null;
                if (!IsStale) CatalogError = result.Message ?? string.Empty;
                return;
            }

            await ReloadAsync();
            if (!IsDisposeRequested && CatalogError is null && !IsStale)
                notifications.Publish(localizer["MarkdownViewer:Workbench:Rescanned"], MoNoticeKind.Success);
        }
        finally
        {
            if (!IsDisposeRequested)
            {
                IsRescanning = false;
                await NotifyStateChangedAsync();
            }
        }
    });

    /// <summary>Opens the selected library's first article in scanner order.</summary>
    public Task OnGroupSelectedAsync(string groupKey)
    {
        if (IsDisposeRequested) return Task.CompletedTask;
        CloseTemporaryPanes();
        NavigateToLocation(LibraryLocation(groupKey, atlas: false));
        return NotifyStateChangedAsync();
    }

    public MarkdownViewerLocation LibraryLocation(string groupKey, bool atlas)
    {
        var group = ResolveTargetGroup(groupKey);
        var culture = ResolveGroupCulture(group, SelectedCulture);
        return new(groupKey, Culture: culture)
        {
            IsAtlas = atlas,
            TreeFilter = string.Equals(SelectedGroupKey, groupKey, StringComparison.Ordinal) ? TreeFilter : null
        };
    }

    public Task ShowAtlasAsync()
    {
        if (SelectedGroupKey is null) return Task.CompletedTask;
        CloseTemporaryPanes();
        NavigateToLocation(LibraryLocation(SelectedGroupKey, atlas: true));
        return NotifyStateChangedAsync();
    }

    public Task ShowArticleAsync()
    {
        NavigateToLocation(CurrentLocation() with { IsAtlas = false });
        return Task.CompletedTask;
    }

    public Task SetTreeFilterAsync(string? value)
    {
        var location = CurrentLocation();
        NavigateToLocation(location with { TreeFilter = value }, replaceHistory: true);
        return Task.CompletedTask;
    }

    public Task ClearSearchHitAsync()
    {
        NavigateToLocation(CurrentLocation() with { SearchHit = null }, replaceHistory: true);
        return Task.CompletedTask;
    }

    private MarkdownViewerLocation CurrentLocation() =>
        MarkdownViewerLocation.FromAbsoluteUri(navigationManager.Uri);

    /// <summary>
    /// Handles a document selection from the document tree.
    /// </summary>
    public Task OnDocumentSelectedAsync(MarkdownDocument? document)
    {
        if (IsDisposeRequested)
        {
            return Task.CompletedTask;
        }

        ResetSearchHighlight();
        _pendingDocumentReveal = IsSidebarTemporary && ShowSidebar && document is not null
            ? new(document.GroupKey, document.RelativePath, document.NavigationRelativePath, document.Culture, _locationVersion)
            : null;
        if (IsSidebarTemporary) SetSidebarOpen(false);
        ClearMissingTranslation();
        CurrentAnchorId = null;
        ScheduleHeadingTrackerRefresh();
        NavigateToLocation(new MarkdownViewerLocation(
            document?.GroupKey ?? SelectedGroupKey,
            document?.NavigationRelativePath,
            Culture: document?.Culture ?? SelectedCulture) { TreeFilter = TreeFilter });
        return Task.CompletedTask;
    }

    /// <summary>
    /// Handles switching to another document language within the current group.
    /// </summary>
    public Task OnLanguageSelectedAsync(string culture)
    {
        if (IsDisposeRequested
            || CurrentGroup is not { IsMultilingual: true }
            || string.IsNullOrWhiteSpace(culture)
            || string.Equals(SelectedCulture, culture, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        ResetSearchHighlight();
        _pendingDocumentReveal = null;
        var targetAnchorId = SelectedDocument is not null ? CurrentAnchorId : null;
        CurrentAnchorId = null;
        DocumentHeadings = [];
        ShowTableOfContents = false;
        ScheduleHeadingTrackerRefresh();

        var targetDocumentRelativePath =
            SelectedDocument?.NavigationRelativePath
            ?? MissingTranslation?.DocumentRelativePath
            ?? UnknownDocumentPath;

        NavigateToLocation(new MarkdownViewerLocation(
            SelectedGroupKey,
            targetDocumentRelativePath,
            targetAnchorId,
            culture) { IsAtlas = IsAtlas, TreeFilter = TreeFilter });

        return Task.CompletedTask;
    }

    /// <summary>
    /// Toggles the sidebar rail.
    /// </summary>
    public void ToggleSidebar()
    {
        if (IsDisposeRequested)
        {
            return;
        }

        SetSidebarOpen(!ShowSidebar);
    }

    /// <summary>
    /// Toggles the table of contents rail.
    /// </summary>
    public void ToggleTableOfContents()
    {
        if (IsDisposeRequested)
        {
            return;
        }

        SetOutlineOpen(!ShowTableOfContents);
    }

    /// <summary>Sets native library visibility, retaining an independent preference for a persistent rail.</summary>
    public void SetSidebarOpen(bool open)
    {
        if (IsDisposeRequested) return;
        ShowSidebar = open && Groups is { Count: > 0 };
        if (CanPinSidebar) _wideSidebarVisible = open;
        else if (open && IsOutlineTemporary) ShowTableOfContents = false;
    }

    /// <summary>Sets native outline visibility, retaining an independent preference for a persistent rail.</summary>
    public void SetOutlineOpen(bool open)
    {
        if (IsDisposeRequested) return;
        ShowTableOfContents = open && Groups is { Count: > 0 } && HasOutline;
        if (CanPinOutline) _wideOutlineVisible = open;
        else if (open && IsSidebarTemporary) ShowSidebar = false;
    }

    /// <summary>Applies the observed workspace content box, after shell, page gutters, and toolbar sizing.</summary>
    public Task OnViewportChangedAsync(double width, double height) => RunOperationAsync(async _ =>
    {
        if (IsDisposeRequested || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return;
        var sidebarWasPinned = CanPinSidebar;
        var outlineWasPinned = CanPinOutline;
        var wasObserved = _ownerObserved;
        _ownerWidth = width;
        _ownerHeight = height;
        _ownerObserved = true;
        if (!wasObserved || sidebarWasPinned != CanPinSidebar)
            ShowSidebar = CanPinSidebar && _wideSidebarVisible;
        if (!wasObserved || outlineWasPinned != CanPinOutline)
            ShowTableOfContents = CanPinOutline && _wideOutlineVisible;
        if (wasObserved && (sidebarWasPinned != CanPinSidebar || outlineWasPinned != CanPinOutline))
            CloseTemporaryPanes();
        await NotifyStateChangedAsync();
    });

    /// <summary>
    /// Updates the heading list reported by the markdown renderer.
    /// </summary>
    public Task OnDocumentHeadingsChangedAsync(IReadOnlyList<MoMarkdownHeading> headings)
    {
        if (IsDisposeRequested || Groups is not { Count: > 0 } || SelectedDocument is null || DocumentContent is null)
        {
            return Task.CompletedTask;
        }

        if (DocumentHeadings.SequenceEqual(headings))
        {
            return Task.CompletedTask;
        }

        var outlineWasPinned = CanPinOutline;
        DocumentHeadings = headings.ToArray();
        if (outlineWasPinned != CanPinOutline)
            ShowTableOfContents = CanPinOutline && _wideOutlineVisible;
        if (!HasOutline) ShowTableOfContents = false;
        CurrentAnchorId = ResolveCurrentAnchorId(CurrentAnchorId);
        ScheduleHeadingTrackerRefresh();
        return NotifyStateChangedAsync();
    }

    /// <summary>
    /// Navigates to a heading inside the active document.
    /// </summary>
    public Task OnHeadingSelectedAsync(string anchorId)
    {
        if (IsDisposeRequested
            || SelectedDocument is null
            || string.IsNullOrWhiteSpace(anchorId))
        {
            return Task.CompletedTask;
        }

        CurrentAnchorId = anchorId;
        if (IsOutlineTemporary) SetOutlineOpen(false);
        ScheduleHeadingTrackerRefresh();
        NavigateToLocation(new MarkdownViewerLocation(
            SelectedGroupKey,
            SelectedDocument.NavigationRelativePath,
            anchorId,
            SelectedCulture) { TreeFilter = TreeFilter, SearchHit = SearchHit }, replaceHistory: true);
        return NotifyStateChangedAsync();
    }

    /// <summary>
    /// Receives hash updates from this viewer's instance-scoped JavaScript session.
    /// </summary>
    public Task OnHashChangedAsync(string? anchorId)
    {
        if (IsDisposeRequested)
        {
            return Task.CompletedTask;
        }

        var normalizedAnchorId = ResolveCurrentAnchorId(anchorId);
        if (string.Equals(CurrentAnchorId, normalizedAnchorId, StringComparison.Ordinal))
        {
            return NotifyStateChangedAsync();
        }

        CurrentAnchorId = normalizedAnchorId;
        return NotifyStateChangedAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0)
        {
            await _disposedCompletion.Task;
            return;
        }

        try
        {
            _renderRequestedAsync = null;

            if (_isAttached)
            {
                navigationManager.LocationChanged -= OnLocationChanged;
                _isAttached = false;
            }

            CancelActiveLocation();
            _groupsReady.TrySetCanceled(_operations.Token);
            var interopSession = _interopSession;
            _interopSession = null;
            var dialogs = _dialogs;
            _dialogs = null;

            // Initiate every owner's retirement before drainage. In particular, dialog decisions
            // and queued JavaScript callbacks must be released while page producers are draining.
            var operationRetirement = _operations.RetireAsync().AsTask();
            var dialogRetirement = dialogs?.DisposeAsync().AsTask() ?? Task.CompletedTask;
            var interopRetirement = interopSession?.DisposeAsync().AsTask() ?? Task.CompletedTask;
            await Task.WhenAll(operationRetirement, dialogRetirement, interopRetirement);
            _disposedCompletion.TrySetResult();
        }
        catch (Exception exception)
        {
            _disposedCompletion.TrySetException(exception);
            throw;
        }
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await LoadGroupsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _groupsReady.TrySetResult();
            _ = QueueLocation(MarkdownViewerLocation.FromAbsoluteUri(navigationManager.Uri));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> LoadGroupsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var readVersion = Interlocked.Increment(ref _catalogReadVersion);
        IsLoading = Groups is null;
        CatalogError = null;
        await NotifyStateChangedAsync();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await markdownFacade.GetAllDocumentGroupsAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposeRequested || readVersion != _catalogReadVersion) return false;

            if (response.IsFailure())
            {
                RecordCatalogFailure(response.Message);
                return false;
            }

            var groups = response.Data ?? throw new InvalidOperationException("The document group read returned no data.");
            var sidebarWasPinned = CanPinSidebar;
            Groups = groups;
            Summary = new MarkdownLibrarySummary(groups);
            CapturedAt = DateTimeOffset.UtcNow;
            IsStale = false;
            if (sidebarWasPinned != CanPinSidebar) ShowSidebar = CanPinSidebar && _wideSidebarVisible;
            if (groups.Count == 0)
            {
                ShowSidebar = false;
                ShowTableOfContents = false;
                _pendingDocumentReveal = null;
            }
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!IsDisposeRequested && readVersion == _catalogReadVersion)
            {
                RecordCatalogFailure(ex.Message);
            }
        }
        finally
        {
            if (!IsDisposeRequested && readVersion == _catalogReadVersion)
            {
                IsLoading = false;
                await NotifyStateChangedAsync();
            }
        }
        return false;
    }

    private void RecordCatalogFailure(string? message)
    {
        IsStale = Groups is not null;
        if (!IsStale) CatalogError = message ?? string.Empty;
    }

    private Task OpenSearchResultAsync(MarkdownSearchSelection selection, string? originCulture)
    {
        if (IsDisposeRequested) return Task.CompletedTask;

        var result = selection.Result;
        var group = ResolveTargetGroup(result.GroupKey);
        if (group is null || !string.Equals(group.Key, result.GroupKey, StringComparison.Ordinal))
            return Task.CompletedTask;

        var culture = group.IsMultilingual ? group.ResolvePreferredLanguage(originCulture) : null;
        _pendingSearchNavigation = new(result, culture);
        var location = new MarkdownViewerLocation(
            result.GroupKey, result.DocumentRelativePath, result.AnchorId, culture ?? originCulture)
        {
            SearchHit = selection.Query,
            TreeFilter = string.Equals(SelectedGroupKey, group.Key, StringComparison.Ordinal) ? TreeFilter : null
        };
        if (string.Equals(location.ToRelativeUri(), navigationManager.ToBaseRelativePath(navigationManager.Uri),
                StringComparison.Ordinal))
            return QueueLocation(location);

        NavigateToLocation(location);
        return Task.CompletedTask;
    }

    private async Task ApplyLocationAsync(
        MarkdownViewerLocation location,
        CancellationToken cancellationToken,
        bool forceReload)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TreeFilter = location.TreeFilter;
        var requestedAnchorId = NormalizeAnchorId(location.AnchorId);
        SelectedCulture = ResolveGlobalCulturePreference(location.Culture);

        var targetGroup = ResolveTargetGroup(location.GroupKey);
        var isAtlas = location.IsAtlas && targetGroup is not null;
        if (IsAtlas != isAtlas) _pendingScrollToTop = true;
        IsAtlas = isAtlas;
        UnknownDocumentPath = null;

        if (targetGroup is null)
        {
            SelectedGroupKey = null;
            CurrentTree = null;
            Chapters = [];
            TreeError = null;
            IsTreeLoading = false;
            ClearMissingTranslation();
            ClearDocumentSelection();
            ResetSearchHighlight();
            await NotifyStateChangedAsync();
            return;
        }

        var activeCulture = ResolveGroupCulture(targetGroup, location.Culture);
        if (targetGroup.IsMultilingual) SelectedCulture = activeCulture;

        if (forceReload || !string.Equals(SelectedGroupKey, targetGroup.Key, StringComparison.Ordinal)
            || (CurrentTree is null && !targetGroup.HasConfigurationError)
            || !string.Equals(_currentTreeCulture, activeCulture, StringComparison.OrdinalIgnoreCase))
        {
            await LoadGroupTreeAsync(targetGroup.Key, activeCulture, requestedAnchorId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }

        var requestedPath = location.DocumentRelativePath;
        if (targetGroup.HasConfigurationError || IsAtlas)
        {
            ClearMissingTranslation();
            ClearDocumentSelection();
            ResetSearchHighlight();
            await NotifyStateChangedAsync();
            return;
        }

        var targetDocument = string.IsNullOrWhiteSpace(requestedPath)
            ? Chapters.FirstOrDefault()
            : targetGroup.FindDocument(requestedPath, activeCulture);
        if (targetDocument is null)
        {
            ResetSearchHighlight();
            ClearDocumentSelection();
            ClearMissingTranslation();
            if (requestedPath is not null)
            {
                if (targetGroup.IsMultilingual && activeCulture is not null
                    && targetGroup.Languages.Any(language => targetGroup.FindDocument(requestedPath, language.Culture) is not null))
                    SetMissingTranslation(requestedPath, activeCulture);
                else
                    UnknownDocumentPath = requestedPath;
            }
            await NotifyStateChangedAsync();
            return;
        }

        ClearMissingTranslation();

        var isCurrentDocument = SelectedDocument is { } selected
                                && string.Equals(selected.GroupKey, targetDocument.GroupKey, StringComparison.Ordinal)
                                && string.Equals(selected.RelativePath, targetDocument.RelativePath, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(selected.Culture, targetDocument.Culture, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(selected.FilePath, targetDocument.FilePath, StringComparison.OrdinalIgnoreCase);
        var searchChanged = forceReload || !isCurrentDocument
            || !string.Equals(SearchHit, location.SearchHit, StringComparison.Ordinal)
            || (location.SearchHit is not null && !string.Equals(_searchAnchor, requestedAnchorId, StringComparison.Ordinal))
            || (location.SearchHit is not null && _pendingSearchNavigation is not null);
        var clickedResult = _pendingSearchNavigation;
        if (searchChanged)
        {
            ResetSearchHighlight();
            SearchHit = location.SearchHit;
            _searchAnchor = requestedAnchorId;
        }

        if (!isCurrentDocument || DocumentContent is null)
        {
            DocumentHeadings = [];
            ShowTableOfContents = false;
            ScheduleHeadingTrackerRefresh();
            if (requestedAnchorId is null) _pendingScrollToTop = true;
            await LoadDocumentAsync(targetDocument, requestedAnchorId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        else if (!string.Equals(_routeAnchor, requestedAnchorId, StringComparison.Ordinal))
        {
            CurrentAnchorId = ResolveCurrentAnchorId(requestedAnchorId);
            ScheduleHeadingTrackerRefresh();
        }
        _routeAnchor = requestedAnchorId;

        if (searchChanged && SearchHit is { } query && ContentError is null)
        {
            if (clickedResult is not null && MatchesSearchTarget(clickedResult.Result, targetDocument)
                && string.Equals(clickedResult.Culture, targetDocument.Culture, StringComparison.OrdinalIgnoreCase))
                _pendingSearchNavigation = clickedResult;
            else
                await RestoreSearchHitAsync(query, requestedAnchorId, targetDocument, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
        }
        await NotifyStateChangedAsync();
    }

    private async Task RestoreSearchHitAsync(
        string query, string? anchor, MarkdownDocument document, CancellationToken cancellationToken)
    {
        var response = await markdownFacade.SearchDocumentsAsync(
            new(query, document.GroupKey, CurrentCulture: document.Culture), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var match = response.Data?.FirstOrDefault(result => MatchesSearchTarget(result, document)
            && (anchor is null || SearchAnchorsEqual(result.AnchorId, anchor)));
        if (match is not null)
            _pendingSearchNavigation = new(match, document.Culture);
        else
            SearchHitFound = false;
    }

    private static bool SearchAnchorsEqual(string? left, string right) =>
        left is not null && string.Equals(Uri.UnescapeDataString(left), Uri.UnescapeDataString(right), StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSearchTarget(MarkdownDocumentSearchResult result, MarkdownDocument document) =>
        string.Equals(result.GroupKey, document.GroupKey, StringComparison.Ordinal)
        && string.Equals(result.DocumentRelativePath, document.NavigationRelativePath, StringComparison.OrdinalIgnoreCase);

    private async Task LoadGroupTreeAsync(
        string groupKey,
        string? culture,
        string? requestedAnchorId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SelectedGroupKey = groupKey;
        ClearDocumentSelection();
        ClearMissingTranslation();
        CurrentAnchorId = requestedAnchorId;
        CurrentTree = null;
        Chapters = [];
        TreeError = null;
        IsTreeLoading = false;
        _currentTreeCulture = culture;

        var group = CurrentGroup;
        if (group is null || group.HasConfigurationError)
        {
            await NotifyStateChangedAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        IsTreeLoading = true;
        await NotifyStateChangedAsync();
        cancellationToken.ThrowIfCancellationRequested();
        var response = await markdownFacade.GetDocumentTreeAsync(groupKey, culture);
        cancellationToken.ThrowIfCancellationRequested();
        IsTreeLoading = false;

        if (response.IsFailure())
        {
            TreeError = response.Message ?? string.Empty;
            Chapters = MarkdownLibrarySummary.DocumentsInOrder(group.GetDocumentTree(culture)).ToArray();
            await NotifyStateChangedAsync();
            return;
        }

        CurrentTree = response.Data;
        Chapters = MarkdownLibrarySummary.DocumentsInOrder(CurrentTree).ToArray();
        await NotifyStateChangedAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task LoadDocumentAsync(
        MarkdownDocument? document,
        string? requestedAnchorId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SelectedDocument = document;
        DocumentContent = null;
        ContentError = null;
        CurrentAnchorId = requestedAnchorId;

        if (document is null)
        {
            IsContentLoading = false;
            await NotifyStateChangedAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        IsContentLoading = true;
        await NotifyStateChangedAsync();
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var response = await markdownFacade.GetDocumentContentAsync(document);
            cancellationToken.ThrowIfCancellationRequested();

            if (response.IsFailure())
            {
                ContentError = response.Message ?? string.Empty;
                return;
            }

            DocumentContent = response.Data;
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested && !IsDisposeRequested)
            {
                IsContentLoading = false;
                await NotifyStateChangedAsync();
            }
        }
    }

    private MarkdownDocumentGroup? ResolveTargetGroup(string? groupKey)
    {
        if (Groups is not { Count: > 0 })
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(groupKey))
        {
            var matchedGroup = Groups.FirstOrDefault(group =>
                string.Equals(group.Key, groupKey, StringComparison.Ordinal));
            if (matchedGroup is not null)
            {
                return matchedGroup;
            }
        }

        return Groups.FirstOrDefault(static group => !group.HasConfigurationError)
               ?? Groups.FirstOrDefault(static group => group.IsValid)
               ?? Groups[0];
    }

    private string? ResolveGroupCulture(MarkdownDocumentGroup? group, string? requestedCulture)
    {
        if (group is not { IsMultilingual: true })
        {
            return SelectedCulture;
        }

        return group.ResolvePreferredLanguage(
            requestedCulture,
            SelectedCulture,
            CultureInfo.CurrentUICulture.Name,
            _localizationProfile.DefaultCulture);
    }

    private string? ResolveGlobalCulturePreference(string? requestedCulture)
    {
        return _localizationProfile.ResolveCulture(
            requestedCulture,
            CultureInfo.CurrentUICulture.Name);
    }

    private void SetMissingTranslation(string documentRelativePath, string targetCulture)
    {
        MissingTranslation = new MarkdownMissingTranslationState(documentRelativePath, targetCulture);
    }

    private void ClearMissingTranslation()
    {
        MissingTranslation = null;
    }

    private void ClearDocumentSelection()
    {
        SelectedDocument = null;
        DocumentContent = null;
        ContentError = null;
        IsContentLoading = false;
        CurrentAnchorId = null;
        DocumentHeadings = [];
        ShowTableOfContents = false;
        ScheduleHeadingTrackerRefresh();
    }

    private void ScheduleHeadingTrackerRefresh()
    {
        _interopSession?.InvalidateHeadingTracker();
        _pendingHeadingTrackerRefresh = true;
    }

    private async Task RefreshHeadingTrackerAsync()
    {
        if (IsDisposeRequested || _interopSession is null)
        {
            return;
        }

        _pendingHeadingTrackerRefresh = false;
        await _interopSession.RefreshHeadingTrackerAsync(
            SelectedDocument is null ? [] : DocumentHeadings, CurrentAnchorId);
    }

    private void ResetSearchHighlight()
    {
        _pendingSearchNavigation = null;
        SearchHit = null;
        SearchHitFound = null;
        _searchAnchor = null;
        _pendingSearchHighlightClear = true;
    }

    private bool CanApplySearchNavigation(PendingSearchNavigation navigation)
    {
        return !IsDisposeRequested
               && _interopSession is not null
               && !IsContentLoading
               && SelectedDocument is not null
               && DocumentContent is not null
               && string.Equals(SelectedDocument.GroupKey, navigation.Result.GroupKey, StringComparison.Ordinal)
               && string.Equals(SelectedDocument.Culture, navigation.Culture, StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   SelectedDocument.NavigationRelativePath,
                   navigation.Result.DocumentRelativePath,
                   StringComparison.OrdinalIgnoreCase);
    }

    private bool CanRevealDocument(DocumentRevealRequest request) => !IsDisposeRequested
        && _interopSession is not null && request.LocationVersion == _locationVersion
        && !IsContentLoading && ContentError is null && DocumentContent is not null
        && SelectedDocument is { } document
        && string.Equals(document.GroupKey, request.GroupKey, StringComparison.Ordinal)
        && string.Equals(document.RelativePath, request.RelativePath, StringComparison.OrdinalIgnoreCase)
        && string.Equals(document.Culture, request.Culture, StringComparison.OrdinalIgnoreCase);

    private void CloseTemporaryPanes()
    {
        if (IsSidebarTemporary) SetSidebarOpen(false);
        if (IsOutlineTemporary) SetOutlineOpen(false);
    }

    private async Task ApplySearchHitAsync(PendingSearchNavigation navigation)
    {
        if (IsDisposeRequested || _interopSession is null)
        {
            return;
        }

        _pendingSearchNavigation = null;
        var searchHit = SearchHit;
        var version = _locationVersion;
        var found = await _interopSession.HighlightSearchHitAsync(navigation.Result.Locator);
        if (IsDisposeRequested || version != _locationVersion || searchHit != SearchHit) return;
        if (!found)
        {
            SearchHitFound = false;
            await NotifyStateChangedAsync();
        }
    }

    private async Task ClearRenderedSearchHitAsync()
    {
        if (IsDisposeRequested || _interopSession is null)
        {
            return;
        }

        _pendingSearchHighlightClear = false;
        await _interopSession.ClearSearchHitAsync();
    }

    private string? ResolveCurrentAnchorId(string? anchorId)
    {
        var normalizedAnchorId = NormalizeAnchorId(anchorId);
        if (normalizedAnchorId is null || DocumentHeadings.Count == 0)
        {
            return normalizedAnchorId;
        }

        foreach (var candidate in GetAnchorCandidates(normalizedAnchorId))
        {
            var matchedHeading = DocumentHeadings.FirstOrDefault(
                heading => string.Equals(heading.Id, candidate, StringComparison.Ordinal)
                    || string.Equals(heading.ExplicitId, candidate, StringComparison.Ordinal));
            if (matchedHeading is not null)
            {
                return matchedHeading.LocationId;
            }
        }

        return normalizedAnchorId;
    }

    private static IEnumerable<string> GetAnchorCandidates(string anchorId)
    {
        yield return anchorId;

        string? decodedAnchorId = null;
        try
        {
            decodedAnchorId = Uri.UnescapeDataString(anchorId);
        }
        catch (UriFormatException)
        {
        }

        if (!string.IsNullOrEmpty(decodedAnchorId)
            && !string.Equals(decodedAnchorId, anchorId, StringComparison.Ordinal))
        {
            yield return decodedAnchorId;

            var encodedDecodedAnchorId = WebUtility.UrlEncode(decodedAnchorId);
            if (!string.Equals(encodedDecodedAnchorId, anchorId, StringComparison.Ordinal))
            {
                yield return encodedDecodedAnchorId;
            }
        }
    }

    private static string? NormalizeAnchorId(string? anchorId)
    {
        if (string.IsNullOrWhiteSpace(anchorId))
        {
            return null;
        }

        var normalizedAnchorId = anchorId.Trim();
        if (normalizedAnchorId.StartsWith('#'))
        {
            normalizedAnchorId = normalizedAnchorId[1..];
        }

        return string.IsNullOrWhiteSpace(normalizedAnchorId) ? null : normalizedAnchorId;
    }

    private void NavigateToLocation(MarkdownViewerLocation location, bool replaceHistory = false)
    {
        if (IsDisposeRequested)
        {
            return;
        }

        var targetUri = location.ToRelativeUri();
        var currentUri = navigationManager.ToBaseRelativePath(navigationManager.Uri);

        if (string.Equals(targetUri, currentUri, StringComparison.Ordinal))
        {
            return;
        }

        navigationManager.NavigateTo(targetUri, replace: replaceHistory);
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        var path = navigationManager.ToBaseRelativePath(e.Location).Split('?', '#')[0];
        if (string.Equals("/" + path, MarkdownViewerLocation.PAGE_URL, StringComparison.OrdinalIgnoreCase))
            _ = QueueLocation(MarkdownViewerLocation.FromAbsoluteUri(e.Location));
    }

    private Task QueueLocation(MarkdownViewerLocation location, bool forceReload = false)
    {
        if (IsDisposeRequested)
        {
            return Task.CompletedTask;
        }

        CancellationTokenSource? previousCancellation;
        CancellationTokenSource operationCancellation;
        lock (_locationOperationsLock)
        {
            if (IsDisposeRequested)
            {
                return Task.CompletedTask;
            }

            previousCancellation = _activeLocationCancellation;
            operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(_operations.Token);
            _activeLocationCancellation = operationCancellation;
            ++_locationVersion;
            if (_pendingDocumentReveal is { } reveal)
            {
                var targetGroup = Groups?.FirstOrDefault(group =>
                    string.Equals(group.Key, location.GroupKey, StringComparison.Ordinal));
                var culture = targetGroup?.IsMultilingual == true
                    ? targetGroup.ResolvePreferredLanguage(location.Culture) : null;
                _pendingDocumentReveal = string.Equals(reveal.GroupKey, location.GroupKey, StringComparison.Ordinal)
                    && string.Equals(reveal.NavigationPath, location.DocumentRelativePath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(reveal.Culture, culture, StringComparison.OrdinalIgnoreCase)
                    ? reveal with { LocationVersion = _locationVersion } : null;
            }
        }
        CancelLocation(previousCancellation);
        if (_operations.TryRunAsync(async _ =>
        {
            await Task.Yield();
            await ProcessLocationAsync(location, operationCancellation, forceReload);
        }, out var operation))
            return operation;
        lock (_locationOperationsLock)
        {
            if (ReferenceEquals(_activeLocationCancellation, operationCancellation))
                _activeLocationCancellation = null;
        }
        operationCancellation.Dispose();
        return Task.CompletedTask;
    }

    private async Task ProcessLocationAsync(
        MarkdownViewerLocation location,
        CancellationTokenSource operationCancellation,
        bool forceReload)
    {
        try
        {
            await _groupsReady.Task.WaitAsync(operationCancellation.Token);
            await ApplyLocationAsync(location, operationCancellation.Token, forceReload);
        }
        catch (OperationCanceledException) when (operationCancellation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsDisposeRequested && !operationCancellation.IsCancellationRequested)
            {
                notifications.Publish(localizer["MarkdownViewer:Messages:LoadDataFailed"], MoNoticeKind.Error);
            }
        }
        finally
        {
            lock (_locationOperationsLock)
            {
                if (ReferenceEquals(_activeLocationCancellation, operationCancellation))
                {
                    _activeLocationCancellation = null;
                }
            }

            operationCancellation.Dispose();
        }
    }

    private Task NotifyStateChangedAsync() => RunOperationAsync(_ =>
        IsDisposeRequested ? Task.CompletedTask : _renderRequestedAsync?.Invoke() ?? Task.CompletedTask);

    private async Task RunOperationAsync(Func<CancellationToken, Task> producer)
    {
        if (!_operations.TryRunAsync(async token =>
        {
            await Task.Yield();
            await producer(token);
        }, out var operation))
            return;

        try { await operation; }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    private void CancelActiveLocation()
    {
        CancellationTokenSource? cancellation;
        lock (_locationOperationsLock) cancellation = _activeLocationCancellation;
        CancelLocation(cancellation);
    }

    private static void CancelLocation(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException)
        {
            // A producer can finish and dispose its source after the cancellation reference was captured.
        }
    }

    private bool IsDisposeRequested => Volatile.Read(ref _disposeRequested) != 0;

    private sealed record PendingSearchNavigation(MarkdownDocumentSearchResult Result, string? Culture);
    private sealed record DocumentRevealRequest(
        string GroupKey, string RelativePath, string NavigationPath, string? Culture, long LocationVersion);
}
