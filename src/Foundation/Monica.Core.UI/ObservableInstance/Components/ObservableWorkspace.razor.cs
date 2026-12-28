using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.Results;
using Monica.Core.UI.ObservableInstance.Dialogs;
using Monica.Core.UI.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Support;
using Monica.UI.Routing;
using Monica.UI.Shared.Components.Dialogs;
using Monica.Modules;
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
    private bool _denied;
    private bool _retentionDisabled;
    private bool _canViewRoles;
    private bool _canViewStacks;
    private ObservableInstanceCapture? _capture;
    private ObservableEvidence? _evidence;
    private string? _readError;

    /// <summary>Gets or sets the shell-selected diagnostic view.</summary>
    [Parameter, EditorRequired] public string View { get; set; } = "Overview";

    private bool IsExceptions => View == "Exceptions";
    private bool RevealRegistry => RendererInfo.IsInteractive && _evidence is { Resources.Length: > 0 }
        && !IsExceptions && _query["section"] == "registry" && _query.Inspector is null;
    private bool HasPage(string location) => ObservableViewQuery.OwnsPath(Navigation, location, IsExceptions);

    protected override Task OnInitializedAsync()
    {
        _query = new(Navigation);
        _locations = new(Navigation);
        _retentionDisabled = IsExceptions && !Services.IsService(typeof(IExceptionMonitor));
        Navigation.LocationChanged += LocationChanged;
        return RefreshAsync();
    }

    private void LocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (_retired || !HasPage(args.Location)) return;
        _ = InvokeAsync(() =>
        {
            if (_retired) return;
            if (!_locations.Observe(args.Location)) return;
            var query = new ObservableViewQuery(Navigation);
            if (query.Unassigned != _query.Unassigned) return;
            if (query.Role != _query.Role && _capture is not null) _evidence = new(_capture, query.Role);
            _query = query;
            StateHasChanged();
        });
    }

    private void SetFilters(IReadOnlyDictionary<string, string?> filters)
    {
        var values = filters.ToDictionary(item => item.Key, item => (object?)item.Value);
        values["section"] = null;
        Navigate(values, replace: false);
    }

    private void OpenInspection(ObservableInspection inspection) => Navigate(inspection.Parameters(), replace: true);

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
        if (_retentionDisabled)
        {
            _denied = _query.Unassigned &&
                !(await Authorizer.AuthorizeAsync(ObservableInstancePermissions.ViewUnassigned, ct: token)).IsAllowed;
            return;
        }

        _canViewRoles = await Access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.RuntimeRoles, token);
        var stacks = IsExceptions && (await Authorizer.AuthorizeAsync(StackTracePermissions.View, ct: token)).IsAllowed;
        if (_query.Unassigned)
        {
            var result = await MonitorService.GetUnassignedExceptionsAsync(token);
            if (_retired || token.IsCancellationRequested || !HasPage(Navigation.Uri)) return;
            if (result.IsFailure())
            {
                Failed(result.Status, result.WithoutData().Message, stacks);
                return;
            }

            _capture = new ObservableInstanceCapture(DateTime.UtcNow, []);
            _evidence = new(_capture, null, stacks ? result.Data : ObservableEvidence.WithoutStacks(result.Data));
        }
        else
        {
            var result = await MonitorService.CaptureAsync(token, includeDetails: IsExceptions);
            if (_retired || token.IsCancellationRequested || !HasPage(Navigation.Uri)) return;
            if (result.IsFailure())
            {
                Failed(result.Status, result.WithoutData().Message, stacks);
                return;
            }

            var snapshots = result.Data!;
            if (IsExceptions && !stacks)
                snapshots = snapshots.Select(item => item with { Window = ObservableEvidence.WithoutStacks(item.Window) }).ToArray();

            _capture = new ObservableInstanceCapture(DateTime.UtcNow, snapshots);
            _evidence = new(_capture, _query.Role);
        }
        _canViewStacks = stacks;
        _readError = null;
        _denied = false;
    }

    private void Failed(ResultStatus status, string? message, bool stacks)
    {
        _denied = status is ResultStatus.Unauthorized or ResultStatus.Forbidden;
        if (_denied || _canViewStacks && !stacks)
        {
            _capture = null;
            _evidence = null;
        }
        _readError = message ?? L["Design:LoadFailedBody"];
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
