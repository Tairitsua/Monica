using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Dialogs;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Configuration.UI.Components;

/// <summary>Saves snapshots and compares retained snapshots in the configuration history view.</summary>
/// <remarks>Each page owns its state and native dialog sessions. Disposal joins actual tokenless producers
/// and rejects late UI adoption; it cannot cancel or reverse a persisted rollback or deletion.</remarks>
public partial class ConfigurationSnapshotsPanel
{
    /// <summary>Reports the timestamp of the evidence displayed under the shared history header.</summary>
    [Parameter] public EventCallback<DateTimeOffset?> ObservedAtChanged { get; set; }
    /// <summary>Reports the number of loaded snapshots. A failed read does not supply a count.</summary>
    [Parameter] public EventCallback<int?> LoadedCountChanged { get; set; }
    private string _reason = string.Empty;
    private bool _capturing;
    private bool _dialogOpen;
    private readonly OperationLifetime _operations = new();
    private ConfigurationSnapshotsState State = default!;
    private long? _originVersion;
    private long? _targetVersion;
    [Parameter] public string? CatalogSearch { get; set; }
    [Parameter] public string? ChangeFilter { get; set; }
    [Parameter] public string? ComparisonView { get; set; }
    [Parameter] public long? RouteOrigin { get; set; }
    [Parameter] public long? RouteTarget { get; set; }
    private int GapCount => State.Versions.Zip(State.Versions.Skip(1))
        .Count(pair => pair.First.SnapshotId - pair.Second.SnapshotId > 1);
    private static string GapLabel(long first, long last) => first == last ? $"#{first}" : $"#{first}–#{last}";

    protected override Task OnParametersSetAsync() => ApplyRoutePairAsync();

    private async Task ApplyRoutePairAsync()
    {
        if (!State.HasVersions || RouteOrigin is null && RouteTarget is null) return;
        var origin = RouteOrigin ?? State.OriginVersion;
        var target = RouteTarget ?? State.TargetVersion;
        if (origin is { } a && target is { } b && (State.OriginVersion != a || State.TargetVersion != b) &&
            State.Versions.Any(s => s.SnapshotId == a) && State.Versions.Any(s => s.SnapshotId == b))
        {
            await State.SelectComparisonAsync(a, b);
            _operations.TryApply(SynchronizePair);
        }
    }

    private Task ChangeOriginAsync(long? version) => version is { } value ? SelectOriginAsync(value) : Task.CompletedTask;
    private Task SelectOriginAsync(long version) { _originVersion = version; return CompareAsync(); }
    private Task ChangeTargetAsync(long? version) { _targetVersion = version; return CompareAsync(); }
    private Task SwapAsync() { (_originVersion, _targetVersion) = (_targetVersion, _originVersion); return CompareAsync(); }

    private void StorePair()
    {
        SynchronizePair();
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
            { ["originId"] = _originVersion, ["targetId"] = _targetVersion }), replace: true);
    }

    protected override async Task OnInitializedAsync()
    {
        State = new ConfigurationSnapshotsState(Snapshots, Notifications, L);
        await ReloadAsync();
    }

    private async Task CaptureAsync()
    {
        if (_capturing || _operations.IsRetired || string.IsNullOrWhiteSpace(_reason)) return;
        _capturing = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                var previous = State.CurrentVersion?.SnapshotId;
                var result = await Snapshots.CaptureAsync(_reason.Trim(), token);
                if (_operations.IsRetired) return;
                if (result.Data is not { } summary)
                {
                    Notifications.Publish(L["Snapshots:Failed"], MoNoticeKind.Error);
                    return;
                }

                _reason = string.Empty;
                Notifications.Publish(L["Snapshots:Captured", summary.SnapshotId], MoNoticeKind.Success);
                await ReloadAsync();
                if (!_operations.IsRetired && previous is { } before &&
                    State.Versions.Any(item => item.SnapshotId == before) &&
                    State.Versions.Any(item => item.SnapshotId == summary.SnapshotId))
                {
                    _originVersion = before;
                    _targetVersion = summary.SnapshotId;
                    await CompareAsync();
                }
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally { _capturing = false; }
    }

    internal async Task ReloadAsync()
    {
        if (_operations.IsRetired) return;
        try
        {
            // The masthead invokes this method through a component reference. Its render can
            // skip the panel when none of the route parameters changed.
            var load = State.LoadAsync();
            if (!load.IsCompleted) StateHasChanged();
            await load;
            if (_operations.IsRetired) return;
            await ObservedAtChanged.InvokeAsync(State.ObservedAt);
            if (_operations.IsRetired) return;
            await LoadedCountChanged.InvokeAsync(State.HasLoadedVersions ? State.Versions.Count : null);
            if (_operations.IsRetired) return;
            _operations.TryApply(SynchronizePair);
            await ApplyRoutePairAsync();
            if (!_operations.IsRetired) StateHasChanged();
        }
        catch (OperationCanceledException) when (_operations.IsRetired || State.IsDisposed) { }
    }

    private void SynchronizePair()
    {
        _originVersion = State.OriginVersion;
        _targetVersion = State.TargetVersion;
    }

    private string SnapshotOption(ConfigurationSnapshotSummary snapshot)
    {
        var identity = $"{ConfigurationSnapshotDisplayFormatter.VersionLabel(snapshot)} · {TimeDisplay.Format(snapshot.CreatedTime)}";
        return ConfigurationSnapshotDisplayFormatter.OperatorTextOrNull(snapshot) is { } actor
            ? $"{identity} ({actor})"
            : identity;
    }

    private async Task SelectSnapshotAsync(long version)
    {
        if (_operations.IsRetired) return;
        try { await State.SelectVersionAsync(version); _operations.TryApply(StorePair); }
        catch (OperationCanceledException) when (_operations.IsRetired || State.IsDisposed) { }
    }

    private async Task ComparePreviousAsync(ConfigurationSnapshotSummary snapshot)
    {
        if (_operations.IsRetired) return;
        try { await State.CompareWithPreviousAsync(snapshot); _operations.TryApply(StorePair); }
        catch (OperationCanceledException) when (_operations.IsRetired || State.IsDisposed) { }
    }

    private async Task CompareAsync()
    {
        if (_operations.IsRetired || _originVersion is not { } origin || _targetVersion is not { } target) return;
        try { await State.SelectComparisonAsync(origin, target); _operations.TryApply(StorePair); }
        catch (OperationCanceledException) when (_operations.IsRetired || State.IsDisposed) { }
    }

    private async Task RollbackAsync(ConfigurationSnapshotSummary snapshot)
    {
        if (_operations.IsRetired || _dialogOpen) return;
        var version = snapshot.SnapshotId;
        _dialogOpen = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                var parameters = new Dictionary<string, object?>();
                parameters[nameof(ConfigurationSnapshotRollbackDialog.SnapshotId)] = version;
                var result = await _operations.ShowDialogAsync(() => Dialogs.Open<ConfigurationSnapshotRollbackDialog>(
                    L["Snapshots:Rollback:Title", ConfigurationSnapshotDisplayFormatter.VersionLabel(version)], parameters));
                if (_operations.IsRetired || result is not { Accepted: true, Value: ConfigurationSnapshotRestoreResult rollback }) return;
                ConfigurationMutationFeedback.Show(rollback.ApplyResult, Notifications, L);
                if (rollback.SkippedDefinitionKeys.Count > 0)
                    Notifications.Publish(L["Snapshots:Rollback:Messages:Skipped", rollback.SkippedDefinitionKeys.Count], MoNoticeKind.Warning);
                if (!_operations.IsRetired) await ReloadAsync();
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
        finally { _operations.TryApply(() => _dialogOpen = false); }
    }

    /// <summary>Closes owned dialogs and drains actual page and state work without disposing borrowed services.</summary>
    public async ValueTask DisposeAsync()
    {
        // Retire both owners before awaiting either, so an admitted callback cannot re-enter the other owner.
        var page = _operations.RetireAsync().AsTask();
        var state = State is null ? Task.CompletedTask : State.DisposeAsync().AsTask();
        await Task.WhenAll(page, state);
    }
}
