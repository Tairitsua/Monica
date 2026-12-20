using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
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
    private string _reason = string.Empty;
    private bool _capturing;
    private readonly OperationLifetime _operations = new();
    private ConfigurationSnapshotsState State = default!;
    private long? _originVersion;
    private long? _targetVersion;
    [Parameter] public string? CatalogSearch { get; set; }
    [Parameter] public string? ChangeFilter { get; set; }
    [Parameter] public string? ComparisonView { get; set; }
    [Parameter] public long? RouteOrigin { get; set; }
    [Parameter] public long? RouteTarget { get; set; }
    private readonly Dictionary<long, ElementReference> _ticks = [];
    private long Gaps => State.Versions.Count == 0 ? 0 : State.Versions[0].SnapshotId - State.Versions[^1].SnapshotId + 1 - State.Versions.Count;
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

    private async Task RulerKeyAsync(KeyboardEventArgs args, long version)
    {
        var offset = args.Key switch { "ArrowLeft" => -1, "ArrowRight" => 1, _ => 0 };
        if (offset == 0) return;
        var versions = State.Versions.Reverse().Select(v => v.SnapshotId).ToArray();
        var next = versions[Math.Clamp(Array.IndexOf(versions, version) + offset, 0, versions.Length - 1)];
        await SelectOriginAsync(next);
        if (_ticks.TryGetValue(next, out var tick)) await tick.FocusAsync();
    }

    private void StorePair()
    {
        SynchronizePair();
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
            { ["originId"] = _originVersion, ["targetId"] = _targetVersion }), replace: true);
    }
    private bool _dialogOpen;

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
            await State.LoadAsync();
            if (_operations.IsRetired) return;
            await ObservedAtChanged.InvokeAsync(State.ObservedAt);
            _operations.TryApply(SynchronizePair);
            await ApplyRoutePairAsync();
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
