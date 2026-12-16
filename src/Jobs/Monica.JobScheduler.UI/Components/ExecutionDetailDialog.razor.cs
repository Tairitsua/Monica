using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Pages;
using Monica.JobScheduler.UI.UIJobScheduler.Components;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.State;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;
using Monica.JobScheduler.UI.UIJobScheduler.Shared;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Monica.Modules;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.Components;

/// <summary>Inspects one exact durable execution and owns its native confirmation, clipboard, and async lifetime.</summary>
public partial class ExecutionDetailDialog : IAsyncDisposable
{
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private JobExecutionsStateFactory PageStateFactory { get; set; } = null!;
    [Inject] private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = null!;
    [Inject] private MoNotifications Notifications { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private SchedulerTimePresentation TimePresentation { get; set; } = null!;
    [Inject] private TimeProvider TimeProvider { get; set; } = null!;
    [Inject] private IOptions<ModuleJobSchedulerUIOption> Options { get; set; } = null!;
    [CascadingParameter] private MoDialogSession Dialog { get; set; } = null!;

    private string AccessDeniedDescription => L["Access:DeniedDescription"].Value;

    /// <summary>
    /// Gets or sets the exact, opaque execution ID loaded once for this native dialog owner.
    /// A caller must open a new dialog for a different identity; whitespace and reserved characters are preserved.
    /// </summary>
    [Parameter, EditorRequired]
    public string InstanceId { get; set; } = string.Empty;

    private readonly SchedulerOperationLifetime _lifetime = new();
    private readonly object _retirementGate = new();
    private TaskCompletionSource? _retirement;
    private ExecutionDetailState? _state;
    private SchedulerDialogSession<CancellationRequest>? _confirmations;
    private bool _retainCancellationOpener;
    private bool _refreshingAutomatically;
    private Task _activeRefresh = Task.CompletedTask;

    protected override async Task OnInitializedAsync()
    {
        if (!Dialog.TryRegisterRetirement(() => RetireAsync().AsTask())) return;
        _confirmations = new(OpenConfirmation, CompleteCancellationAsync);
        var state = PageStateFactory.CreateDetailState(InstanceId);
        _state = state;
        state.StateChanged += OnStateChangedAsync;
        Authentication.AuthenticationStateChanged += IdentityChanged;
        try { await _lifetime.RunAsync(_ => state.InitializeAsync()); }
        catch (OperationCanceledException) when (_lifetime.IsRetired) { }
        if (!_lifetime.IsRetired && state.Execution is { IsTerminal: false } && Options.Value.AutoRefreshInterval > TimeSpan.Zero)
            _activeRefresh = ObserveActiveExecutionAsync(state);
    }

    private void IdentityChanged(Task<AuthenticationState> identity) => _ = InvokeAsync(async () =>
    {
        if (_state is not { } state || _lifetime.IsRetired) return;
        try { await state.IdentityChangedAsync(); }
        catch (OperationCanceledException) when (_lifetime.IsRetired || state.IsDisposed) { }
    });

    private async Task ObserveActiveExecutionAsync(ExecutionDetailState state)
    {
        try
        {
            await _lifetime.RunAsync(async cancellationToken =>
            {
                using var timer = new PeriodicTimer(Options.Value.AutoRefreshInterval, TimeProvider);
                while (state.Execution is { IsTerminal: false } && await timer.WaitForNextTickAsync(cancellationToken))
                {
                    await InvokeAsync(async () =>
                    {
                        if (state.IsMutating || _lifetime.IsRetired) return;
                        _refreshingAutomatically = true;
                        try { await RefreshAsync(); }
                        finally { _refreshingAutomatically = false; }
                    });
                }
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired || state.IsDisposed) { }
    }

    private Task OnStateChangedAsync() => _lifetime.IsRetired ? Task.CompletedTask : InvokeAsync(() =>
    {
        if (_lifetime.IsRetired) return;
        StateHasChanged();
    });

    private async Task RefreshAsync()
    {
        if (_state is not { } state || state.IsLoading || _lifetime.IsRetired) return;
        try { await _lifetime.RunAsync(_ => state.RefreshAsync()); }
        catch (OperationCanceledException) when (_lifetime.IsRetired || state.IsDisposed) { }
    }

    private async Task CopyDiagnosticsAsync()
    {
        if (_state is not { Execution: { } execution, ObservedAtUtc: { } observedAtUtc } state || _lifetime.IsRetired) return;
        var snapshot = ExecutionUiPresentation.ExportDiagnostics(execution, observedAtUtc);
        try
        {
            await _lifetime.RunAsync(async cancellationToken =>
            {
                if (!await state.ReauthorizeAsync() || _lifetime.IsRetired) return;
                bool copied;
                try { copied = await JsRuntime.InvokeAsync<bool>("MoClipboard.copyText", cancellationToken, snapshot); }
                catch (JSException) { copied = false; }
                catch (JSDisconnectedException)
                {
                    if (_lifetime.IsRetired) return;
                    copied = false;
                }
                if (!_lifetime.IsRetired)
                    Notifications.Publish(copied ? L["ExecutionDetail:Copied"] : L["ExecutionDetail:CopyFailed"],
                        copied ? MoNoticeKind.Success : MoNoticeKind.Warning);
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired || state.IsDisposed) { }
    }

    private async Task CancelAsync(JobExecutionSummary execution)
    {
        var state = _state;
        var exactId = execution.InstanceId;
        if (state is null || state.IsMutating || execution.IsTerminal || execution.CancellationRequestedAtUtc.HasValue || _confirmations is null || _lifetime.IsRetired) return;
        // Keep the actual native confirmation opener available when cancellation makes the record terminal.
        _retainCancellationOpener = true;
        try
        {
            if (!await state.ReauthorizeAsync() || _lifetime.IsRetired || _state != state) return;
            await _confirmations.OpenAsync(new(state, exactId));
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired || state.IsDisposed) { }
    }

    private MoDialogSession OpenConfirmation(CancellationRequest request) =>
        Dialogs.OpenConfirmation(L["Executions:Cancel:Title"], L["Executions:Cancel:Message", request.InstanceId],
            L["Executions:Actions:Cancel"], L["Common:Keep"], danger: true);

    private async Task CompleteCancellationAsync(CancellationRequest request, MoDialogOutcome confirmation)
    {
        if (_lifetime.IsRetired || _state != request.State || !confirmation.Accepted) return;
        try
        {
            // The state owns one immutable identity; verify it still matches the actual native request.
            if (!string.Equals(request.InstanceId, request.State.InstanceId, StringComparison.Ordinal)) return;
            var result = await request.State.RequestCancellationAsync();
            if (_lifetime.IsRetired) return;
            var feedback = ExecutionUiPresentation.GetCancellationFeedback(result, L);
            Notifications.Publish(feedback.Message, feedback.Kind);
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired || request.State.IsDisposed) { }
    }

    private void OpenJobDetails()
    {
        if (_lifetime.IsRetired) return;
        var template = _state?.Execution?.Template;
        var returnUrl = Navigation.ToAbsoluteUri(Navigation.Uri).PathAndQuery;
        Dialog.Cancel();
        Navigation.NavigateTo(template is null ? JobCatalogPage.PAGE_URL
            : JobSchedulerUiUrls.JobDefinition(new JobId(template.OwnerKey, template.JobKey), returnUrl));
    }

    private void Close() => Dialog.Cancel();

    private void OpenExecutionLedger()
    {
        if (_lifetime.IsRetired || _state?.Execution is not { } execution) return;
        var url = $"{JobExecutionsPage.PAGE_URL}?q={Uri.EscapeDataString(execution.InstanceId)}&owner={Uri.EscapeDataString(execution.Template.OwnerKey)}&job={Uri.EscapeDataString(execution.Template.JobKey)}&range=all";
        Dialog.Cancel();
        Navigation.NavigateTo(url);
    }

    private async Task CopyInstanceIdAsync()
    {
        if (_state is not { } state || _lifetime.IsRetired) return;
        var exactId = InstanceId;
        try
        {
            await _lifetime.RunAsync(async token =>
            {
                if (!await state.ReauthorizeAsync() || _lifetime.IsRetired) return;
                var copied = await JsRuntime.InvokeAsync<bool>("MoClipboard.copyText", token, exactId);
                if (!_lifetime.IsRetired)
                    Notifications.Publish(L[copied ? "Workspace:IdCopied" : "ExecutionDetail:CopyFailed"], copied ? MoNoticeKind.Success : MoNoticeKind.Warning);
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired || state.IsDisposed) { }
        catch (JSException) { if (!_lifetime.IsRetired) Notifications.Publish(L["ExecutionDetail:CopyFailed"], MoNoticeKind.Warning); }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => RetireAsync();

    private ValueTask RetireAsync()
    {
        TaskCompletionSource completion;
        lock (_retirementGate)
        {
            if (_retirement is not null) return new(_retirement.Task);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion;
        }
        var state = _state;
        Authentication.AuthenticationStateChanged -= IdentityChanged;
        if (state is not null) state.StateChanged -= OnStateChangedAsync;
        var operations = _lifetime.RetireAsync(() => ValueTask.CompletedTask);
        var confirmations = _confirmations?.DisposeAsync() ?? ValueTask.CompletedTask;
        var stateRetirement = state?.DisposeAsync() ?? ValueTask.CompletedTask;
        _ = CompleteRetirementAsync([operations, confirmations, stateRetirement, new ValueTask(_activeRefresh)], completion);
        return new(completion.Task);
    }

    private static async Task CompleteRetirementAsync(ValueTask[] owners, TaskCompletionSource completion)
    {
        var failures = new List<Exception>();
        foreach (var owner in owners)
        {
            try { await owner; } catch (Exception exception) { failures.Add(exception); }
        }
        if (failures.Count == 0) completion.TrySetResult();
        else completion.TrySetException(new AggregateException("Execution inspector retirement failed.", failures));
    }

    private sealed record CancellationRequest(ExecutionDetailState State, string InstanceId);
}
