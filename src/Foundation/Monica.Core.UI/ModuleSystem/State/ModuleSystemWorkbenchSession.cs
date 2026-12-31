using System.Text.Json;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.Core.UI.ModuleSystem.Support;

namespace Monica.Core.UI.ModuleSystem.State;

internal sealed record ModuleDiagnosticsCalls(
    Func<Task<Result<ModuleDiagnosticsSnapshot>>> GetSnapshot,
    Func<Task<Result<TypeDiscoveryAssemblyInventory>>> GetAssemblyInventory,
    Func<ModuleKey, Task<Result<ModuleOptionDiagnostics>>> GetModuleOptions,
    Func<Task<Result<ModuleDiagnosticsExport>>> CreateExport,
    Func<Task<Result<IReadOnlyList<ResourceActivationObservation>>>>? GetResourceActivations = null,
    Func<ModuleKey, CancellationToken, Task<Result<ModuleExplanation>>>? ExplainModule = null);

/// <summary>
/// Owns the snapshot, module selection, lazy requests, comparison, and polling lifetime of one page.
/// </summary>
public sealed class ModuleSystemWorkbenchSession : IAsyncDisposable
{
    private const int MODULE_DRAWER_CONFIGURATION_TAB_INDEX = 3;
    private static readonly JsonSerializerOptions IMPORT_JSON_OPTIONS = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ModuleDiagnosticsCalls _calls;
    private readonly Func<Task<bool>> _authorize;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly TimeSpan _pollingInterval;
    private readonly Dictionary<ModuleKey, ModuleOptionDiagnostics> _optionsByModule = [];
    private readonly Dictionary<ModuleKey, ModuleOptionLoadEntry> _optionLoadsByModule = [];
    private readonly Dictionary<ModuleKey, ModuleExplanation> _explanations = [];
    private CancellationTokenSource? _explanationRequest;
    private PeriodicTimer? _pollingTimer;
    private Task? _pollingTask;
    private int _snapshotRequestVersion;
    private int _inventoryRequestVersion;
    private int _baselineRequestVersion;
    private int _optionRequestVersion;
    private int _activationRequestVersion;
    private bool _disposed;

    internal ModuleSystemWorkbenchSession(
        ModuleDiagnosticsCalls calls,
        Func<Task<bool>>? authorize = null,
        TimeSpan? pollingInterval = null)
    {
        _calls = calls;
        _authorize = authorize ?? (() => Task.FromResult(true));
        _pollingInterval = pollingInterval ?? TimeSpan.FromSeconds(1);
    }

    /// <summary>Raised after an accepted state transition.</summary>
    public event Action? Changed;

    /// <summary>Gets the latest internally consistent snapshot.</summary>
    public ModuleDiagnosticsSnapshot? Snapshot { get; private set; }

    internal ModuleWorkbenchEvidence Evidence { get; private set; } = default!;

    /// <summary>Gets the main snapshot request state.</summary>
    public ModuleSystemWorkbenchLoadState LoadState { get; private set; } =
        ModuleSystemWorkbenchLoadState.InitialLoading;

    /// <summary>Gets the initial-load failure, when no snapshot is available.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Gets the most recent refresh failure while older data remains visible.</summary>
    public string? RefreshError { get; private set; }

    /// <summary>Gets the last successful live resource admission view, separate from the startup snapshot.</summary>
    public IReadOnlyList<ResourceActivationObservation>? ResourceActivations { get; private set; }

    /// <summary>Gets the time of the last successful live resource read, independently of the snapshot clock.</summary>
    public DateTimeOffset? ResourceActivationsReadAt { get; private set; }

    /// <summary>Gets the live resource view's read state; a failed refresh retains the previous successful view.</summary>
    public ModuleSystemLazyLoadState ResourceActivationsState { get; private set; }

    /// <summary>Gets whether the most recent facade boundary denied the current circuit.</summary>
    public bool IsAccessDenied { get; private set; }

    /// <summary>Gets the module selected for the detail drawer or dependency graph.</summary>
    public ModuleDiagnosticsModule? SelectedModule { get; private set; }

    /// <summary>Gets whether the module detail drawer is open.</summary>
    public bool IsModuleDrawerOpen { get; private set; }

    /// <summary>Gets the selected detail-drawer tab index.</summary>
    public int ModuleDrawerTabIndex { get; private set; }

    /// <summary>Gets the lazy assembly inventory.</summary>
    public TypeDiscoveryAssemblyInventory? AssemblyInventory { get; private set; }

    /// <summary>Gets the lazy assembly inventory state.</summary>
    public ModuleSystemLazyLoadState AssemblyInventoryState { get; private set; }

    /// <summary>Gets the assembly-inventory load error.</summary>
    public string? AssemblyInventoryError { get; private set; }

    /// <summary>Gets the current portable comparison, when a compatible baseline has been imported.</summary>
    public ModuleDiagnosticsComparison? Comparison { get; private set; }

    /// <summary>Gets the stable import error code owned by UI localization.</summary>
    public ModuleDiagnosticsBaselineError BaselineError { get; private set; }

    /// <summary>Gets the selected module's composition evidence for the current snapshot revision.</summary>
    public ModuleExplanation? SelectedModuleExplanation =>
        SelectedModule is { } module ? _explanations.GetValueOrDefault(module.ModuleKey) : null;

    /// <summary>Gets the current selection's lazy explanation request state.</summary>
    public ModuleSystemLazyLoadState SelectedModuleExplanationState { get; private set; }

    /// <summary>Gets the last explanation failure for the current selection, if any.</summary>
    public string? SelectedModuleExplanationError { get; private set; }

    /// <summary>Gets the safely projected options already loaded for the selected module.</summary>
    public ModuleOptionDiagnostics? SelectedModuleOptions =>
        SelectedModule is not null && _optionsByModule.TryGetValue(SelectedModule.ModuleKey, out var options)
            ? options
            : null;

    /// <summary>Gets the selected module's bounded-configuration request state.</summary>
    public ModuleSystemLazyLoadState SelectedModuleOptionsState =>
        SelectedModule is not null && _optionLoadsByModule.TryGetValue(SelectedModule.ModuleKey, out var entry)
            ? entry.State
            : ModuleSystemLazyLoadState.NotRequested;

    /// <summary>Gets the selected module's bounded-configuration request error.</summary>
    public string? SelectedModuleOptionsError =>
        SelectedModule is not null && _optionLoadsByModule.TryGetValue(SelectedModule.ModuleKey, out var entry)
            ? entry.Error
            : null;

    /// <summary>Gets the number of assemblies that failed resolution or only partially loaded.</summary>
    public int AssemblyAttentionCount => AssemblyInventory is null
        ? 0
        : AssemblyInventory.ResolutionFailedCount + AssemblyInventory.PartialTypeLoadCount;

    /// <summary>Loads the first snapshot and starts the one-second live polling clock only when needed.</summary>
    public Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LoadState = ModuleSystemWorkbenchLoadState.InitialLoading;
        return RequestSnapshotAsync(isInitial: true);
    }

    /// <summary>Refreshes the snapshot while preserving the currently rendered revision.</summary>
    public Task RefreshAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        InvalidateOptionDiagnosticsRequests();
        return RequestSnapshotAsync(isInitial: Snapshot is null);
    }

    /// <summary>Reads current native resource admission after rechecking the page's access policy.</summary>
    public async Task RefreshResourceActivationsAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var version = Interlocked.Increment(ref _activationRequestVersion);
        ResourceActivationsState = ModuleSystemLazyLoadState.Loading;
        NotifyChanged();
        if (!await EnsureAuthorizedAsync(() => version == Volatile.Read(ref _activationRequestVersion))) return;
        var result = _calls.GetResourceActivations is { } load ? await load() : null;
        if (_disposed || version != Volatile.Read(ref _activationRequestVersion)) return;
        if (result is not null && result.IsSuccess() && result.Data is { } resources)
        {
            ResourceActivations = resources;
            ResourceActivationsReadAt = DateTimeOffset.UtcNow;
            ResourceActivationsState = ModuleSystemLazyLoadState.Ready;
        }
        else
        {
            ResourceActivationsState = ModuleSystemLazyLoadState.Failed;
        }
        NotifyChanged();
    }

    /// <summary>Selects a module and synchronizes every workbench evidence view.</summary>
    public void SelectModule(ModuleDiagnosticsModule? module, bool openDrawer = true, int drawerTabIndex = 0)
    {
        var nextTabIndex = Math.Max(0, drawerTabIndex);
        var selectionChanged = SelectedModule?.ModuleKey != module?.ModuleKey;
        if (selectionChanged
            || (ModuleDrawerTabIndex == MODULE_DRAWER_CONFIGURATION_TAB_INDEX
                && nextTabIndex != MODULE_DRAWER_CONFIGURATION_TAB_INDEX))
        {
            InvalidateOptionDiagnosticsRequests();
        }

        SelectedModule = module;
        if (selectionChanged) ResetExplanationRequest();
        IsModuleDrawerOpen = module is not null && openDrawer;
        ModuleDrawerTabIndex = nextTabIndex;
        NotifyChanged();
    }

    /// <summary>Closes the module detail drawer without clearing synchronized selection.</summary>
    public void CloseModuleDrawer()
    {
        IsModuleDrawerOpen = false;
        InvalidateOptionDiagnosticsRequests();
        NotifyChanged();
    }

    /// <summary>Sets the drawer tab and retires configuration requests when leaving Options.</summary>
    public void SetModuleDrawerTab(int tabIndex)
    {
        var nextTabIndex = Math.Max(0, tabIndex);
        if (ModuleDrawerTabIndex == MODULE_DRAWER_CONFIGURATION_TAB_INDEX
            && nextTabIndex != MODULE_DRAWER_CONFIGURATION_TAB_INDEX)
        {
            InvalidateOptionDiagnosticsRequests();
        }

        ModuleDrawerTabIndex = nextTabIndex;
        NotifyChanged();
    }

    /// <summary>Loads the separately cached assembly inventory on first disclosure.</summary>
    public async Task EnsureAssemblyInventoryLoadedAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (AssemblyInventoryState is ModuleSystemLazyLoadState.Loading or ModuleSystemLazyLoadState.Ready)
        {
            return;
        }

        var requestVersion = Interlocked.Increment(ref _inventoryRequestVersion);
        AssemblyInventoryState = ModuleSystemLazyLoadState.Loading;
        AssemblyInventoryError = null;
        NotifyChanged();
        if (!await EnsureAuthorizedAsync())
        {
            if (_disposed)
            {
                return;
            }

            AssemblyInventoryState = ModuleSystemLazyLoadState.Failed;
            AssemblyInventoryError = "Module diagnostics access was denied.";
            NotifyChanged();
            return;
        }

        CompleteAssemblyInventoryRequest(requestVersion, await _calls.GetAssemblyInventory());
    }

    /// <summary>Returns the sanitized current-schema payload produced by Core after rechecking access.</summary>
    public async Task<Result<ModuleDiagnosticsExport>> CreateExportAsync()
    {
        return await EnsureAuthorizedAsync()
            ? await _calls.CreateExport()
            : Result.Failure<ModuleDiagnosticsExport>("Module diagnostics access was denied.");
    }

    /// <summary>
    /// Loads composition provenance on demand. Successful results are shared by the drawer and graph
    /// until the composition or revision changes. A retry supersedes any outstanding request.
    /// </summary>
    public async Task EnsureSelectedModuleExplanationLoadedAsync(bool retry = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (SelectedModule is not { } module || _calls.ExplainModule is not { } explain) return;
        if (!retry && SelectedModuleExplanationState is ModuleSystemLazyLoadState.Loading or ModuleSystemLazyLoadState.Ready)
            return;

        var key = module.ModuleKey;
        _explanations.Remove(key);
        ResetExplanationRequest();
        using var request = new CancellationTokenSource();
        _explanationRequest = request;
        bool IsCurrent() => !_disposed && ReferenceEquals(_explanationRequest, request);
        SelectedModuleExplanationState = ModuleSystemLazyLoadState.Loading;
        NotifyChanged();
        try
        {
            var authorized = await EnsureAuthorizedAsync(IsCurrent);
            if (!IsCurrent()) return;
            if (!authorized)
            {
                SelectedModuleExplanationError = "Module diagnostics access was denied.";
            }
            else
            {
                var result = await explain(key, request.Token);
                if (!IsCurrent()) return;
                if (result.IsSuccess() && result.Data is { } explanation)
                    _explanations[key] = explanation;
                else
                    SelectedModuleExplanationError = result.WithoutData().Message ?? "Module explanation unavailable.";
            }

            SelectedModuleExplanationState = SelectedModuleExplanationError is null
                ? ModuleSystemLazyLoadState.Ready
                : ModuleSystemLazyLoadState.Failed;
            NotifyChanged();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // A new selection, refresh or teardown has already replaced this request.
        }
        finally
        {
            if (IsCurrent()) _explanationRequest = null;
        }
    }

    private void ResetExplanationRequest()
    {
        var previous = _explanationRequest;
        _explanationRequest = null;
        previous?.Cancel();
        SelectedModuleExplanationError = null;
        SelectedModuleExplanationState = SelectedModuleExplanation is null
            ? ModuleSystemLazyLoadState.NotRequested
            : ModuleSystemLazyLoadState.Ready;
    }

    /// <summary>Loads or retries the selected module's public configuration catalog with bounded values.</summary>
    public async Task EnsureSelectedModuleOptionsLoadedAsync(bool retry = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (SelectedModule is null)
        {
            return;
        }

        var moduleKey = SelectedModule.ModuleKey;
        var existingState = _optionLoadsByModule.GetValueOrDefault(moduleKey)?.State
                            ?? ModuleSystemLazyLoadState.NotRequested;
        if (!retry && existingState is ModuleSystemLazyLoadState.Loading or ModuleSystemLazyLoadState.Ready)
        {
            return;
        }

        var requestVersion = Interlocked.Increment(ref _optionRequestVersion);
        _optionLoadsByModule[moduleKey] = new ModuleOptionLoadEntry(ModuleSystemLazyLoadState.Loading, null);
        NotifyChanged();
        var isAuthorized = await EnsureAuthorizedAsync(() => IsCurrentOptionRequest(requestVersion, moduleKey));
        if (!IsCurrentOptionRequest(requestVersion, moduleKey))
        {
            return;
        }

        if (!isAuthorized)
        {
            _optionLoadsByModule[moduleKey] = new ModuleOptionLoadEntry(
                ModuleSystemLazyLoadState.Failed,
                "Module diagnostics access was denied.");
            NotifyChanged();
            return;
        }

        var result = await _calls.GetModuleOptions(moduleKey);
        if (!IsCurrentOptionRequest(requestVersion, moduleKey))
        {
            return;
        }

        var error = result.WithoutData();
        var options = result.Data;
        if (result.IsFailure() || options is null)
        {
            _optionLoadsByModule[moduleKey] = new ModuleOptionLoadEntry(
                ModuleSystemLazyLoadState.Failed,
                error.Message ?? "The module options were unavailable.");
        }
        else
        {
            _optionsByModule[moduleKey] = options;
            _optionLoadsByModule[moduleKey] = new ModuleOptionLoadEntry(ModuleSystemLazyLoadState.Ready, null);
        }

        NotifyChanged();
    }

    /// <summary>Imports and validates one browser-supplied sanitized baseline.</summary>
    public async Task ImportBaselineAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(stream);
        var requestVersion = Interlocked.Increment(ref _baselineRequestVersion);
        BaselineError = ModuleDiagnosticsBaselineError.None;
        NotifyChanged();

        ModuleDiagnosticsExport? baseline;
        using var importCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetimeCancellation.Token);
        try
        {
            baseline = await JsonSerializer.DeserializeAsync<ModuleDiagnosticsExport>(
                stream,
                IMPORT_JSON_OPTIONS,
                importCancellation.Token);
        }
        catch (OperationCanceledException) when (importCancellation.IsCancellationRequested)
        {
            return;
        }
        catch (JsonException)
        {
            CompleteBaselineRequest(requestVersion, null, ModuleDiagnosticsBaselineError.InvalidJson);
            return;
        }

        if (baseline is null)
        {
            CompleteBaselineRequest(requestVersion, null, ModuleDiagnosticsBaselineError.InvalidJson);
            return;
        }

        if (baseline.SchemaVersion != ModuleDiagnosticsSnapshot.CURRENT_SCHEMA_VERSION)
        {
            CompleteBaselineRequest(requestVersion, null, ModuleDiagnosticsBaselineError.IncompatibleSchema);
            return;
        }

        if (!IsStructurallyValidBaseline(baseline))
        {
            CompleteBaselineRequest(requestVersion, null, ModuleDiagnosticsBaselineError.InvalidJson);
            return;
        }

        CompleteBaselineRequest(requestVersion, baseline, ModuleDiagnosticsBaselineError.None);
    }

    /// <summary>Removes the client-owned baseline without changing the live snapshot.</summary>
    public void RemoveBaseline()
    {
        Interlocked.Increment(ref _baselineRequestVersion);
        Comparison = null;
        BaselineError = ModuleDiagnosticsBaselineError.None;
        NotifyChanged();
    }

    internal async Task<bool> UseCurrentBaselineAsync()
    {
        var version = Interlocked.Increment(ref _baselineRequestVersion);
        var result = await CreateExportAsync();
        if (_disposed || version != Volatile.Read(ref _baselineRequestVersion)) return true;
        if (result.IsFailure() || result.Data is not { } baseline) return false;

        CompleteBaselineRequest(version, baseline, ModuleDiagnosticsBaselineError.None);
        return true;
    }

    internal int BeginSnapshotRequest(bool isInitial)
    {
        ResetExplanationRequest();
        var requestVersion = Interlocked.Increment(ref _snapshotRequestVersion);
        LoadState = isInitial
            ? ModuleSystemWorkbenchLoadState.InitialLoading
            : ModuleSystemWorkbenchLoadState.Refreshing;
        LoadError = null;
        RefreshError = null;
        NotifyChanged();
        return requestVersion;
    }

    internal bool CompleteSnapshotRequest(int requestVersion, Result<ModuleDiagnosticsSnapshot> result)
    {
        if (_disposed || requestVersion != Volatile.Read(ref _snapshotRequestVersion))
        {
            return false;
        }

        var error = result.WithoutData();
        var snapshot = result.Data;
        if (result.IsFailure() || snapshot is null)
        {
            if (Snapshot is null)
            {
                LoadState = ModuleSystemWorkbenchLoadState.Failed;
                LoadError = error.Message ?? "The module diagnostics snapshot was unavailable.";
            }
            else
            {
                LoadState = ModuleSystemWorkbenchLoadState.Ready;
                RefreshError = error.Message ?? "The module diagnostics snapshot was unavailable.";
            }

            NotifyChanged();
            return true;
        }

        if (Snapshot?.CompositionId != snapshot.CompositionId || Snapshot.Revision != snapshot.Revision)
        {
            _explanations.Clear();
            ResetExplanationRequest();
        }

        if (!ReferenceEquals(Snapshot, snapshot)) Evidence = new(snapshot);
        Snapshot = snapshot;
        LoadState = ModuleSystemWorkbenchLoadState.Ready;
        LoadError = null;
        RefreshError = null;
        ReconcileSelection(snapshot);
        if (Comparison is not null)
        {
            Comparison = ModuleDiagnosticsComparison.Create(snapshot, Comparison.Baseline);
        }

        if (snapshot.IsFinal)
        {
            StopPolling();
        }
        else
        {
            EnsurePolling();
        }

        NotifyChanged();
        return true;
    }

    internal bool CompleteAssemblyInventoryRequest(
        int requestVersion,
        Result<TypeDiscoveryAssemblyInventory> result)
    {
        if (_disposed || requestVersion != Volatile.Read(ref _inventoryRequestVersion))
        {
            return false;
        }

        var error = result.WithoutData();
        var inventory = result.Data;
        if (result.IsFailure() || inventory is null)
        {
            AssemblyInventoryState = ModuleSystemLazyLoadState.Failed;
            AssemblyInventoryError = error.Message ?? "The assembly inventory was unavailable.";
        }
        else
        {
            AssemblyInventory = inventory;
            AssemblyInventoryState = ModuleSystemLazyLoadState.Ready;
            AssemblyInventoryError = null;
        }

        NotifyChanged();
        return true;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _explanations.Clear();
        ResetExplanationRequest();
        InvalidateOptionDiagnosticsRequests();
        _optionsByModule.Clear();
        _optionLoadsByModule.Clear();
        await _lifetimeCancellation.CancelAsync();
        StopPolling();
        if (_pollingTask is not null)
        {
            try
            {
                await _pollingTask;
            }
            catch (OperationCanceledException)
            {
                // Page-owned polling was canceled during deterministic teardown.
            }
        }

        Changed = null;
        _lifetimeCancellation.Dispose();
    }

    private async Task RequestSnapshotAsync(bool isInitial)
    {
        var requestVersion = BeginSnapshotRequest(isInitial);
        if (!await EnsureAuthorizedAsync())
        {
            return;
        }

        CompleteSnapshotRequest(requestVersion, await _calls.GetSnapshot());
    }

    private void EnsurePolling()
    {
        if (_disposed || _pollingTask is { IsCompleted: false })
        {
            return;
        }

        _pollingTimer = new PeriodicTimer(_pollingInterval);
        _pollingTask = PollAsync(_pollingTimer, _lifetimeCancellation.Token);
    }

    private void StopPolling()
    {
        _pollingTimer?.Dispose();
        _pollingTimer = null;
    }

    private async Task PollAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (_disposed || Snapshot?.IsFinal == true)
                {
                    return;
                }

                await RequestSnapshotAsync(isInitial: Snapshot is null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected when the page is disposed.
        }
    }

    private void ReconcileSelection(ModuleDiagnosticsSnapshot snapshot)
    {
        InvalidateOptionDiagnosticsRequests();
        if (SelectedModule is not null)
        {
            SelectedModule = snapshot.Modules.FirstOrDefault(module =>
                module.ModuleKey == SelectedModule.ModuleKey);
        }

        SelectedModule ??= ResolveLargestBlockingContributor(snapshot)
                           ?? snapshot.Modules
                               .Where(static module => module.IsActive)
                               .OrderByDescending(ModuleCost)
                               .FirstOrDefault();
    }

    private static ModuleDiagnosticsModule? ResolveLargestBlockingContributor(ModuleDiagnosticsSnapshot snapshot)
    {
        var key = snapshot.BlockingChain
            .OrderByDescending(static segment => segment.BlockingDurationMs)
            .Select(static segment => (ModuleKey?)segment.ModuleKey)
            .FirstOrDefault();
        return key is null
            ? null
            : snapshot.Modules.FirstOrDefault(module => module.ModuleKey == key.Value);
    }

    private void CompleteBaselineRequest(
        int requestVersion,
        ModuleDiagnosticsExport? baseline,
        ModuleDiagnosticsBaselineError error)
    {
        if (_disposed || requestVersion != Volatile.Read(ref _baselineRequestVersion))
        {
            return;
        }

        if (error != ModuleDiagnosticsBaselineError.None || baseline is null || Snapshot is null)
        {
            BaselineError = error == ModuleDiagnosticsBaselineError.None
                ? ModuleDiagnosticsBaselineError.SnapshotUnavailable
                : error;
            NotifyChanged();
            return;
        }

        Comparison = ModuleDiagnosticsComparison.Create(Snapshot, baseline);
        BaselineError = ModuleDiagnosticsBaselineError.None;
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        if (!_disposed)
        {
            Changed?.Invoke();
        }
    }

    private void InvalidateOptionDiagnosticsRequests()
    {
        Interlocked.Increment(ref _optionRequestVersion);
        var loadingModuleKeys = _optionLoadsByModule
            .Where(static pair => pair.Value.State == ModuleSystemLazyLoadState.Loading)
            .Select(static pair => pair.Key)
            .ToArray();
        foreach (var moduleKey in loadingModuleKeys)
        {
            _optionLoadsByModule.Remove(moduleKey);
        }

        var revealedModuleKeys = _optionsByModule
            .Where(static pair =>
                pair.Value.ExposureMode == ModuleOptionDiagnosticsExposureMode.RevealSensitive)
            .Select(static pair => pair.Key)
            .ToArray();
        foreach (var moduleKey in revealedModuleKeys)
        {
            _optionsByModule.Remove(moduleKey);
            _optionLoadsByModule.Remove(moduleKey);
        }
    }

    private bool IsCurrentOptionRequest(int requestVersion, ModuleKey moduleKey) =>
        !_disposed
        && requestVersion == Volatile.Read(ref _optionRequestVersion)
        && SelectedModule?.ModuleKey == moduleKey;

    private async Task<bool> EnsureAuthorizedAsync(Func<bool>? canAcceptCompletion = null)
    {
        if (_disposed || canAcceptCompletion?.Invoke() == false)
        {
            return false;
        }

        var isAuthorized = await _authorize();
        if (_disposed || canAcceptCompletion?.Invoke() == false)
        {
            return false;
        }

        IsAccessDenied = !isAuthorized;
        if (!isAuthorized)
        {
            StopPolling();
            if (Snapshot is null)
            {
                LoadState = ModuleSystemWorkbenchLoadState.Failed;
            }

            NotifyChanged();
        }

        return isAuthorized;
    }

    private static double ModuleCost(ModuleDiagnosticsModule module) =>
        module.SerialCallbackDurationMs + module.StartupWorkDurationMs;

    private static bool IsStructurallyValidBaseline(ModuleDiagnosticsExport baseline)
    {
        if (string.IsNullOrWhiteSpace(baseline.CompositionId)
            || baseline.Summary is null
            || baseline.Modules.IsDefault
            || baseline.Edges.IsDefault
            || baseline.TraceSpans.IsDefault
            || !IsFiniteNonNegative(baseline.Summary.TotalCompositionDurationMs)
            || (baseline.Summary.ApplicationStartupDurationMs is { } applicationStartupDurationMs
                && !IsFiniteNonNegative(applicationStartupDurationMs))
            || !IsFiniteNonNegative(baseline.Summary.TypeDiscoveryDurationMs))
        {
            return false;
        }

        var moduleIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in baseline.Modules)
        {
            if (string.IsNullOrWhiteSpace(module.ModuleId)
                || string.IsNullOrWhiteSpace(module.TypeName)
                || string.IsNullOrWhiteSpace(module.AssemblyName)
                || !moduleIds.Add(module.ModuleId))
            {
                return false;
            }
        }

        var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in baseline.Edges)
        {
            if (!moduleIds.Contains(edge.SourceModuleId)
                || !moduleIds.Contains(edge.TargetModuleId)
                || !edgeIds.Add($"{edge.SourceModuleId}\u001f{edge.TargetModuleId}"))
            {
                return false;
            }
        }

        var spanIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var span in baseline.TraceSpans)
        {
            if (string.IsNullOrWhiteSpace(span.SpanId)
                || !spanIds.Add(span.SpanId)
                || !IsFiniteNonNegative(span.StartedOffsetMs)
                || !double.IsFinite(span.EndedOffsetMs)
                || span.EndedOffsetMs < span.StartedOffsetMs
                || (span.ModuleId is not null && !moduleIds.Contains(span.ModuleId)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsFiniteNonNegative(double value) => double.IsFinite(value) && value >= 0;

    private sealed record ModuleOptionLoadEntry(ModuleSystemLazyLoadState State, string? Error);
}

/// <summary>Defines stable baseline import failures whose display text belongs to Monica.UI.</summary>
public enum ModuleDiagnosticsBaselineError
{
    /// <summary>No error is present.</summary>
    None,

    /// <summary>The selected file is not a valid diagnostics export.</summary>
    InvalidJson,

    /// <summary>The selected export uses a different schema version.</summary>
    IncompatibleSchema,

    /// <summary>No current snapshot is available for comparison.</summary>
    SnapshotUnavailable
}
