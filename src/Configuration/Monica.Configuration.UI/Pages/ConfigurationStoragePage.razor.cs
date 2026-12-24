using Monica.UI.Hosting;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Pages;

/// <summary>Reviews registered storage capabilities and independently accepted store-operation evidence.</summary>
/// <remarks>
/// Observations are local accepted reads, not a single transaction or continuous health check. The page owns
/// tokenless storage reads. Custom owners must await teardown; services remain borrowed.
/// </remarks>
public partial class ConfigurationStoragePage
{
    /// <summary>Gets the Configuration Storage route.</summary>
    public const string PAGE_URL = ConfigurationUiRoutes.STORAGE_ROUTE;
    private readonly OperationLifetime _operations = new();
    private ConfigurationStoragePageState? _state;
    private ConfigurationStorageOverview? _overview => _state?.Overview.Value ?? _state?.Overview.StaleValue;
    private IReadOnlyList<ConfigurationStoreState> _states => _state?.StoreStates.Value ?? _state?.StoreStates.StaleValue ?? [];
    private bool _loading => _loadingValidation || Diagnostics.HasManagedStore && (_state?.Loading ?? true);
    private bool _loadingValidation;
    private ConfigurationValidationReport? _validationReport;
    private string? _validationError;
    private IReadOnlyDictionary<string, long>? _unregistered;
    private string? _unregisteredError;
    private bool _hasLoadedOverview => _state?.Overview.HasLoaded == true || _state?.Overview.StaleValue is not null;
    private string? _overviewLoadError => _state?.Overview.Error;
    private string? _storeStateLoadError => _state?.StoreStates.Error;
    private DateTimeOffset? _overviewObservedAtUtc => _state?.Overview.ObservedAtUtc ?? _state?.Overview.StaleAt;
    private DateTimeOffset? _storeStatesObservedAtUtc => _state?.StoreStates.ObservedAtUtc ?? _state?.StoreStates.StaleAt;

    private ConfigurationStoreDescriptor? Store => _overview?.Store;
    private ConfigurationStoreState? LatestOperation => _states.FirstOrDefault(state =>
        (Store is null || string.Equals(state.StoreKey, Store.StoreKey, StringComparison.OrdinalIgnoreCase))
        && HasRecordedOperation(state));

    protected override async Task OnInitializedAsync()
    {
        _state = new(Diagnostics, L["Common:Errors:LoadFailed"], _operations);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_operations.IsRetired || _state is null) return;
        _loadingValidation = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                if (Diagnostics.HasManagedStore)
                {
                    await _state.LoadAsync();
                    var documents = await Diagnostics.GetUnregisteredDocumentsAsync(token);
                    if (_operations.IsRetired) return;
                    _unregistered = documents.Data;
                    _unregisteredError = documents.IsFailure() ? documents.Message ?? L["Common:Errors:LoadFailed"] : null;
                }
                var report = await Diagnostics.GetRuntimeValidationReportAsync(token);
                if (_operations.IsRetired) return;
                _validationReport = report.Data;
                _validationError = report.IsFailure() ? report.Message ?? L["Common:Errors:LoadFailed"] : null;
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally { if (!_operations.IsRetired) _loadingValidation = false; }
    }

    private static bool HasRecordedOperation(ConfigurationStoreState? state) =>
        state is not null && (state.LastOperationTime.HasValue ||
                              !state.LastOperationSucceeded ||
                              !string.IsNullOrWhiteSpace(state.LastError));

    /// <summary>Joins admitted storage reads before releasing the page.</summary>
    public ValueTask DisposeAsync() => _operations.RetireAsync();

}
