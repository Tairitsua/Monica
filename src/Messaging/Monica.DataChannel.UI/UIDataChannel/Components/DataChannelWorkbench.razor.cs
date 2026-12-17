using Monica.UI.Authorization;
using Monica.Modules;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core.Results;
using Monica.DataChannel.UI.Localization;
using Monica.DataChannel.UI.UIDataChannel.Dialogs;
using Monica.DataChannel.Models;
using Monica.DataChannel.UI.UIDataChannel.State;
using Monica.DataChannel.UI.UIDataChannel.Support;
using Monica.DataChannel.UI.Pages;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.DataChannel.UI.UIDataChannel.Components;

/// <summary>A routed DataChannel workflow borrowing circuit evidence and owning admitted work and native dialogs.</summary>
public partial class DataChannelWorkbench : IAsyncDisposable
{
    [Inject] private PermissionViewState Permissions { get; set; } = null!;
    [Inject] private DataChannelWorkbenchState State { get; set; } = null!;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private MoNotifications Notifications { get; set; } = null!;
    [Inject] private IStringLocalizer<DataChannelResource> L { get; set; } = null!;
    [Inject] private ILogger<DataChannelWorkbench> Logger { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    /// <summary>Gets or sets whether this route presents retained exception evidence instead of the channel directory.</summary>
    [Parameter] public bool Exceptions { get; set; }

    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private readonly object _ownershipGate = new();
    private readonly HashSet<TaskCompletionSource> _admitted = [];
    private readonly HashSet<string> _pendingChannels = new(StringComparer.Ordinal);
    private Task? _dispose;
    private bool _retired;
    private bool _debuggerOpen;
    private DataChannelManagementSnapshot? _capture;
    private DataChannelView? _view;
    private DataChannelQuery Query { get; set; } = new();
    private DataChannelView? View
    {
        get
        {
            if (!ReferenceEquals(_capture, State.Snapshot))
            {
                _capture = State.Snapshot;
                _view = _capture is null ? null : new DataChannelView(_capture);
            }
            return _view;
        }
    }

    /// <summary>Creates a component-local lifetime. Injected circuit state and host services remain borrowed.</summary>
    public DataChannelWorkbench() => _token = _lifetime.Token;

    protected override Task OnInitializedAsync()
    {
        Query = DataChannelQuery.Read(Navigation.ToAbsoluteUri(Navigation.Uri));
        Navigation.LocationChanged += OnLocationChanged;
        return State.Snapshot is null ? RefreshAsync() : Task.CompletedTask;
    }

    private bool IsChannelBusy(string channelId) => State.IsRefreshing || _pendingChannels.Contains(channelId);
    private bool SetupBusy => State.IsRefreshing || _pendingChannels.Count > 0;
    private string ScopeUrl(bool exceptions) => new DataChannelQuery { Channel = Query.Channel }.Url(exceptions);

    private Task RefreshAsync() => RunOwned(State.RefreshAsync);

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        _ = InvokeAsync(() =>
        {
            if (_retired) return;
            var uri = Navigation.ToAbsoluteUri(args.Location);
            var ownPath = Exceptions ? UIDataChannelExceptionsPage.PAGE_URL : UIDataChannelPage.PAGE_URL;
            var mountedPath = Navigation.ToAbsoluteUri(ownPath.TrimStart('/')).AbsolutePath;
            if (!uri.AbsolutePath.TrimEnd('/').Equals(mountedPath, StringComparison.OrdinalIgnoreCase)) return;
            Query = DataChannelQuery.Read(uri);
            StateHasChanged();
        });
    }

    private void ChangeFilter(DataChannelQuery next) =>
        Navigate(next, replace: Query.Inspect == next.Inspect);

    private void CloseSheet() => Navigate(Query.Close(), replace: true);

    private void Navigate(DataChannelQuery next, bool replace)
    {
        if (Query == next) return;
        Navigation.NavigateTo(next.Url(Exceptions), replace: replace);
    }

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (_retired || _debuggerOpen || !Query.Debugger || Query.Inspect is not { } id ||
            View?.ById.GetValueOrDefault(id) is not { } channel)
        {
            return Task.CompletedTask;
        }
        var component = channel.FindDebugger(Query.CaptureKey);
        _debuggerOpen = true;
        return RunOwned(async token =>
        {
            try
            {
                if (component is null || !(await Permissions.EvaluateAsync(DataChannelPermissions.Debug, ct: token)).IsAllowed)
                {
                    Notifications.Publish(L["Design:DebuggerUnavailable"], MoNoticeKind.Warning);
                    return;
                }

                var title = L[channel.Status.Flow is null ? "Workbench:DebuggerDialogTitle" : "Typed:Debugger:Title"];
                await ShowOwnedAsync<MessageDebuggerDialog>(title.Value, new Dictionary<string, object?>
                {
                    [nameof(MessageDebuggerDialog.Channel)] = channel,
                    [nameof(MessageDebuggerDialog.InitialKey)] = DataChannelVisual.SelectionKey(component),
                    [nameof(MessageDebuggerDialog.OnCapturePointChanged)] = EventCallback.Factory.Create<string>(this, ChangeCapturePoint)
                }, token, closeOnNavigation: false);
                if (!_retired) await State.RefreshAsync(token);
            }
            finally
            {
                _debuggerOpen = false;
                if (!_retired)
                {
                    if (Query.Inspect == id && Query.Debugger)
                        Navigate(Query.Tab is null ? Query.Close() : Query with { Debugger = false, DebuggerKey = null }, replace: true);
                    else
                        await InvokeAsync(StateHasChanged);
                }
            }
        });
    }

    private void ChangeCapturePoint(string key)
    {
        if (Query.Debugger) Navigate(Query with { DebuggerKey = key, Component = key }, replace: true);
    }

    private Task StartSetupAsync(string setupId) => ExecuteSetupAsync(setupId, State.StartSetupAsync, "Setup:Started");
    private Task StopSetupAsync(string setupId) => ExecuteSetupAsync(setupId, State.StopSetupAsync, "Setup:Stopped");
    private Task RestartSetupAsync(string setupId) => ExecuteSetupAsync(setupId, State.RestartSetupAsync, "Setup:Restarted");

    private Task ExecuteSetupAsync(string setupId, Func<string, CancellationToken, Task<Result>> command, string successKey) =>
        ExecuteChannelAsync("setup:" + setupId, async token =>
        {
            var outcome = await command(setupId, token);
            Report(outcome, successKey, setupId, token);
            await State.RefreshAsync(token);
        });

    private Task ReinitializeAsync(string channelId) => ExecuteChannelAsync(channelId, async token =>
    {
        var outcome = await State.ReinitializeAsync(channelId, token);
        Report(outcome, "Workbench:ReinitializeSucceeded", channelId, token);
        await State.RefreshAsync(token);
    });

    private Task ClearHistoryAsync(string channelId) => ExecuteChannelAsync(channelId, async token =>
    {
        var exactId = channelId;
        var confirmation = await ShowOwnedAsync<ClearChannelHistoryDialog>(L["Workbench:ClearHistoryTitle"].Value,
            new Dictionary<string, object?> { [nameof(ClearChannelHistoryDialog.ChannelId)] = exactId }, token);
        token.ThrowIfCancellationRequested();
        if (confirmation is not { Accepted: true, Value: true }) return;
        var outcome = await State.ClearHistoryAsync(exactId, token);
        Report(outcome, "Workbench:HistoryCleared", exactId, token);
        await State.RefreshAsync(token);
    });

    private Task ExecuteChannelAsync(string channelId, Func<CancellationToken, Task> action)
    {
        return RunOwned(async token =>
        {
            lock (_ownershipGate)
            {
                if (!_pendingChannels.Add(channelId)) return;
            }
            try { await action(token); }
            finally
            {
                lock (_ownershipGate) { _pendingChannels.Remove(channelId); }
                if (!_retired) await InvokeAsync(StateHasChanged);
            }
        });
    }

    private void Report(Result result, string successKey, string channelId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (result.IsFailure()) Notifications.Publish(result.Message ?? L["Workbench:OperationFailed"].Value, MoNoticeKind.Error);
        else Notifications.Publish(L[successKey, channelId].Value, MoNoticeKind.Success);
    }

    private async Task<MoDialogOutcome> ShowOwnedAsync<T>(string title, Dictionary<string, object?> parameters,
        CancellationToken cancellationToken, bool closeOnNavigation = true) where T : IComponent
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = Dialogs.Open<T>(title, parameters, new MoDialogOptions { CloseOnNavigation = closeOnNavigation });
        await using var cancellation = cancellationToken.Register(session.Cancel);
        var result = await session.Completion;
        await session.Retirement;
        return result;
    }

    private Task RunOwned(Func<CancellationToken, Task> action)
    {
        TaskCompletionSource completion;
        lock (_ownershipGate)
        {
            if (_retired) return Task.CompletedTask;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _admitted.Add(completion);
        }
        return RunAdmissionAsync(action, completion);
    }

    private async Task RunAdmissionAsync(Func<CancellationToken, Task> action, TaskCompletionSource completion)
    {
        var cancellationToken = _token;
        try { cancellationToken.ThrowIfCancellationRequested(); await action(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Logger.LogError(exception, "DataChannel workbench operation failed");
            if (!_retired && !cancellationToken.IsCancellationRequested)
                Notifications.Publish(L["Workbench:OperationFailed"].Value, MoNoticeKind.Error);
        }
        finally
        {
            lock (_ownershipGate) { _admitted.Remove(completion); }
            completion.TrySetResult();
        }
    }

    /// <summary>Closes all owned native dialogs and drains actual admitted work before disposing this component lifetime.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_ownershipGate)
        {
            _retired = true;
            return new ValueTask(_dispose ??= RetireAsync());
        }
    }

    private async Task RetireAsync()
    {
        Navigation.LocationChanged -= OnLocationChanged;
        var failures = new List<Exception>();
        try { _lifetime.Cancel(); }
        catch (Exception exception) { failures.Add(exception); }
        Task[] pending;
        lock (_ownershipGate) pending = _admitted.Select(admission => admission.Task).ToArray();
        foreach (var operation in pending) await ObserveAsync(operation);
        _lifetime.Dispose();
        if (failures.Count > 0) throw new AggregateException("DataChannel workbench retirement failed.", failures);

        async Task ObserveAsync(Task operation)
        {
            try { await operation; }
            catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
            catch (Exception exception) { failures.Add(exception); }
        }
    }
}
