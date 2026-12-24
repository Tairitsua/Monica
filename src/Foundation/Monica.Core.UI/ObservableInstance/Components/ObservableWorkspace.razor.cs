using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.Results;
using Monica.Core.UI.ObservableInstance.Dialogs;
using Monica.Core.UI.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Support;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Shared.Components.Visual;
using Monica.UI.Shared.Services;

namespace Monica.Core.UI.ObservableInstance.Components;

public partial class ObservableWorkspace
{
    internal const string CHART_ASSET = "_content/Monica.Core.UI/js/observable-instance.js";
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _operation;
    private Task? _retirement;
    private MoDialogSession? _confirmation;
    private MoQueryNavigation _locations = null!;
    private ObservableViewQuery _query = default!;
    private bool _retired;
    private bool _busy;

    /// <summary>Gets or sets the shell-selected diagnostic view.</summary>
    [Parameter, EditorRequired] public string View { get; set; } = "Overview";

    private bool HasResources => Workspace.Evidence?.Resources.Length > 0;
    private bool RevealRegistry => RendererInfo.IsInteractive && HasResources && !IsExceptions && _query["section"] == "registry";
    private bool IsExceptions => View == "Exceptions";
    private MoVisualRole StatusRole => Workspace.ReadError is not null
        ? Workspace.Evidence is null ? MoVisualRole.Error : MoVisualRole.Warning
        : Workspace.Evidence is null && _busy ? MoVisualRole.Info : MoVisualRole.Neutral;

    private string StatusKey => Workspace.ReadError is not null
        ? Workspace.Evidence is null ? "Design:StatusFailed" : "Design:StatusStale"
        : Workspace.Evidence is null && _busy ? "Design:StatusLoading"
        : Workspace.Evidence?.Resources.Length == 0 ? "Design:StatusEmpty" : "Design:StatusManual";

    protected override Task OnInitializedAsync()
    {
        _query = new(Navigation);
        _locations = new(Navigation);
        Navigation.LocationChanged += LocationChanged;
        return RefreshAsync();
    }

    private void LocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (_retired || !ObservableViewQuery.OwnsPath(Navigation, args.Location)) return;
        _ = InvokeAsync(() =>
        {
            if (_retired) return;
            if (!_locations.Observe(args.Location)) return;
            _query = new(Navigation);
            StateHasChanged();
        });
    }

    private string Link(string path) => ObservableViewQuery.Link(Navigation, path);

    private static MoVisualRole ReviewRole(ObservableEvidence evidence) =>
        evidence.Unhealthy.Length > 0 || evidence.Capture.RetainedExceptions > 0 ? MoVisualRole.Error :
        evidence.ReviewCount > 0 ? MoVisualRole.Warning : MoVisualRole.Neutral;

    private void SetFilters(IReadOnlyDictionary<string, string?> filters)
    {
        var values = filters.ToDictionary(item => item.Key, item => (object?)item.Value);
        values["section"] = null;
        Navigate(values, replace: true);
    }

    private void OpenInspection(ObservableInspection inspection) => Navigate(new Dictionary<string, object?>
    {
        ["inspect"] = inspection.Id,
        ["registration"] = Workspace.Evidence?.ById.GetValueOrDefault(inspection.Id)?.Snapshot.Identity.RegistrationId,
        ["tab"] = inspection.Tab is null || inspection.Tab == "current" && !IsExceptions ? null : inspection.Tab,
        ["seq"] = inspection.Sequence
    }, replace: false);

    private void CloseInspection() => Navigate(new Dictionary<string, object?>
    {
        ["inspect"] = null, ["registration"] = null, ["tab"] = null, ["seq"] = null
    }, replace: false);

    private void Navigate(IReadOnlyDictionary<string, object?> values, bool replace)
        => _locations.Set(values, replace);

    private Task RefreshAsync() => StartOperation(ReadAsync);

    private Task StartOperation(Func<CancellationToken, Task> action)
    {
        if (_retired || _operation is { IsCompleted: false }) return Task.CompletedTask;
        return _operation = RunAsync(action);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        _busy = true;
        try
        {
            await Task.Yield();
            _lifetime.Token.ThrowIfCancellationRequested();
            await action(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally
        {
            if (!_retired)
            {
                _busy = false;
                StateHasChanged();
            }
        }
    }

    private async Task ReadAsync(CancellationToken token)
    {
        var result = await MonitorService.CaptureAsync(token, includeDetails: IsExceptions);
        if (_retired || token.IsCancellationRequested || !ObservableViewQuery.OwnsPath(Navigation, Navigation.Uri)) return;

        if (result.IsFailure())
        {
            Workspace.ReadError = result.WithoutData().Message;
            return;
        }

        Workspace.Evidence = new ObservableEvidence(new ObservableInstanceCapture(DateTime.UtcNow, result.Data!));
        Workspace.ReadError = null;
    }

    private Task ClearHistoryAsync(ObservableInstanceSnapshot snapshot) => StartOperation(async token =>
    {
        _confirmation = Dialogs.Open<ObservableClearHistoryDialog>(
            L["Design:ClearTitle"],
            new Dictionary<string, object?> { [nameof(ObservableClearHistoryDialog.Instance)] = snapshot },
            new MoDialogOptions { Width = "32rem" });
        var decision = await _confirmation.Completion;
        _confirmation = null;

        if (!decision.Accepted || _retired) return;
        var result = await MonitorService.ClearInstanceHistoryAsync(snapshot.Identity, token);
        if (_retired) return;
        if (result.IsFailure())
        {
            Notifications.Publish(L["Design:ClearRejectedToast"], MoNoticeKind.Warning);
            return;
        }

        Notifications.Publish(L["Design:ClearedToast", snapshot.Resource.Name], MoNoticeKind.Success);
        await ReadAsync(token);
    });

    /// <summary>Retires the route's pending work and its destructive-action confirmation.</summary>
    public ValueTask DisposeAsync() => new(_retirement ??= RetireAsync());

    private async Task RetireAsync()
    {
        _retired = true;
        Navigation.LocationChanged -= LocationChanged;
        _confirmation?.Cancel();
        await _lifetime.CancelAsync();
        try
        {
            if (_operation is { } operation) await operation;
        }
        finally
        {
            _lifetime.Dispose();
        }
    }
}
