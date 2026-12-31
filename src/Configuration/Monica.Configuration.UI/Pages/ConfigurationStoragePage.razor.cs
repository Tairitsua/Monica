using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;
using Monica.Configuration.UI.Dialogs;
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
    private Components.ConfigurationReloadStatusButton? _reloadStatus;

    private async Task RefreshWorkspaceAsync()
    {
        await LoadAsync();
        if (!_operations.IsRetired && _reloadStatus is not null) await _reloadStatus.RefreshAsync();
    }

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
    private bool _purging;
    private bool CanPurge => Facade.MaintenanceReadOnlyReason is null && _state?.Overview.Value?.Store.IsWritable == true;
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
                    _unregistered = documents.IsFailure() ? null : documents.Data;
                    _unregisteredError = documents.IsFailure() ? documents.Message ?? L["Common:Errors:LoadFailed"] : null;
                }
                var report = await Diagnostics.GetRuntimeValidationReportAsync(token);
                if (_operations.IsRetired) return;
                _validationReport = report.IsFailure() ? null : report.Data;
                _validationError = report.IsFailure() ? report.Message ?? L["Common:Errors:LoadFailed"] : null;
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally { if (!_operations.IsRetired) _loadingValidation = false; }
    }

    private async Task PurgeAsync(ConfigurationDefinitionPurgeRequest request)
    {
        if (_purging || _loading || _operations.IsRetired || !CanPurge) return;
        _purging = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                var parameters = new Dictionary<string, object?> { [nameof(ConfigurationPurgeDialog.Request)] = request };
                var confirmation = await _operations.ShowDialogAsync(() =>
                    Dialogs.Open<ConfigurationPurgeDialog>(L["StorageDesign:ConfirmTitle"], parameters));
                if (_operations.IsRetired || confirmation is not { Accepted: true, Value: ConfigurationDefinitionPurgeRequest accepted }
                    || accepted != request || !CanPurge) return;

                token.ThrowIfCancellationRequested();
                var result = await Diagnostics.PurgeDefinitionAsync(accepted, token);
                if (_operations.IsRetired) return;
                if (result.IsFailure())
                    Notifications.Publish(L["StorageDesign:Failed", accepted.DefinitionKey, result.Message ?? string.Empty], MoNoticeKind.Error);
                else
                    Notifications.Publish(L["StorageDesign:Removed", accepted.DefinitionKey], MoNoticeKind.Success);
                await LoadAsync();
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally { _purging = false; }
    }

    private static bool HasRecordedOperation(ConfigurationStoreState? state) =>
        state is not null && (state.LastOperationTime.HasValue ||
                              !state.LastOperationSucceeded ||
                              !string.IsNullOrWhiteSpace(state.LastError));

    /// <summary>Joins admitted storage reads before releasing the page.</summary>
    public ValueTask DisposeAsync() => _operations.RetireAsync();

}
