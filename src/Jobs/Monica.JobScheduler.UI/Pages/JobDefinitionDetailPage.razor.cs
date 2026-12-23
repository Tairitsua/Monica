using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.Core.Results;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Executions.Support;
using Monica.JobScheduler.UI.Shared;
using Monica.JobScheduler.UI.State;
using Monica.JobScheduler.UI.Support;
using Monica.Modules;
using Monica.UI.Authorization;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.Pages;

/// <summary>Composes one exact definition's immutable contract, editable policy and bounded operational evidence.</summary>
/// <remarks>
/// Every route creates its own state and native dialog owner. Dialog requests freeze their exact definition and
/// observation before an incomplete await; route retirement closes and drains actual native results. Modal
/// openers remain focusable while duplicate admission is rejected by the dialog owner.
/// </remarks>
public partial class JobDefinitionDetailPage : IAsyncDisposable
{
    /// <summary>Gets the route pattern for one owner-scoped job definition.</summary>
    public const string PAGE_URL = "/job-scheduler/jobs/{OwnerKey}/{JobKey}";

    /// <summary>Gets or sets the exact route-provided owner key without trimming or case normalization.</summary>
    [Parameter] public string OwnerKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the exact route-provided logical job key without trimming or case normalization.</summary>
    [Parameter] public string JobKey { get; set; } = string.Empty;

    /// <summary>Gets the route-held evidence, schedule or policy workspace selection.</summary>
    [SupplyParameterFromQuery(Name = "view")] public string? View { get; set; }

    /// <summary>Gets the exact execution to inspect in the context of this owner and job.</summary>
    [SupplyParameterFromQuery(Name = "instanceId")] public string? InstanceId { get; set; }

    /// <summary>Gets the optional schedule-editor deep link.</summary>
    [SupplyParameterFromQuery(Name = "edit")] public string? Edit { get; set; }
    /// <summary>Gets the internal scheduler route whose filters are restored by the dossier's back link.</summary>
    [SupplyParameterFromQuery(Name = "return")] public string? Return { get; set; }

    [Inject] private JobDefinitionDetailPageStateFactory PageStateFactory { get; set; } = null!;
    [Inject] private JobSchedulerFacade Facade { get; set; } = null!;
    [Inject] private PermissionViewState Permissions { get; set; } = null!;
    [Inject] private MoDialogs Dialogs { get; set; } = null!;
    [Inject] private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;
    [Inject] private MoNotifications Notifications { get; set; } = null!;
    [Inject] private SchedulerTimePresentation TimePresentation { get; set; } = null!;
    [Inject] private TimeProvider TimeProvider { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private readonly OperationLifetime _lifetime = new();
    private readonly object _disposeGate = new();
    private TaskCompletionSource? _retirement;
    private JobDefinitionDetailPageState? PageState { get; set; }
    private SchedulerDialogSession<DetailDialogRequest>? _dialogs;
    private Func<Task>? _stateChangedHandler;
    private int _stateVersion;
    private bool _disposed;
    private object? _commandAdmission;
    private bool _openedRouteDialog;
    private (string? Edit, string? InstanceId) _appliedDialog;
    private string ReturnUrl => JobSchedulerUiUrls.ReturnLink(Navigation, Return);
    private string SelectedView => View is "schedule" or "policy" ? View : "evidence";

    private void SelectView(string view) => Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("view", view == "evidence" ? null : view));

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_openedRouteDialog || _disposed || _dialogs is null || PageState is not { IsAuthorized: true, Summary: { } summary } state
            || _commandAdmission is not null || state.IsMutating) return;
        var requested = _appliedDialog;
        if (requested.Edit != "cron" && string.IsNullOrWhiteSpace(requested.InstanceId)) return;
        _openedRouteDialog = true;
        bool IsCurrent() => !_disposed && ReferenceEquals(PageState, state) && state.IsAuthorized && requested == _appliedDialog;
        try
        {
            await _lifetime.RunAsync(async token =>
            {
                if (requested.Edit == "cron")
                {
                    var access = await Permissions.EvaluateAsync(JobSchedulerPermissions.UpdatePolicy, summary.Definition.Resource(), token);
                    if (!IsCurrent()) return;
                    if (access.IsAllowed) await OpenDialogAsync(DetailDialogKind.Schedule);
                    else Notifications.Publish(L["Access:ActionDenied"], MoNoticeKind.Info);
                    return;
                }

                var id = requested.InstanceId!;
                if (summary.LatestExecution?.InstanceId != id && !state.RecentActivity.Items.Any(record => record.InstanceId == id)
                    && !state.RecentFailureActivity.Items.Any(record => record.InstanceId == id)
                    && !state.RunningActivity.Items.Any(record => record.InstanceId == id))
                {
                    // A bookmarked record can outlive the forty-row sample. Verify its exact job before opening it.
                    var result = await Facade.GetExecutionAsync(id, token);
                    if (!IsCurrent()) return;
                    if (result.IsFailure() || result.Data?.Template is not { } template ||
                        template.OwnerKey != state.JobId.OwnerKey || template.JobKey != state.JobId.JobKey)
                    {
                        Notifications.Publish(result.WithoutData().DisplayMessage(L) ?? L["ExecutionDetail:NotFound"], MoNoticeKind.Warning);
                        ClearExecutionRoute();
                        return;
                    }
                }
                if (IsCurrent()) await OpenDialogAsync(DetailDialogKind.Execution, id);
            });
        }
        catch (OperationCanceledException) when (_disposed) { }
    }

    private void ClearExecutionRoute() =>
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("instanceId", (string?)null), replace: true);

    private string PageTitleText => PageState?.Summary?.Definition.EffectiveConfiguration.JobName ?? L["JobDetail:PageTitle"];

    protected override async Task OnParametersSetAsync()
    {
        if (_disposed) return;
        var route = Navigation.ToBaseRelativePath(Navigation.Uri);
        const string LEGACY_PREFIX = "job-scheduler/catalog/";
        if (route.StartsWith(LEGACY_PREFIX, StringComparison.OrdinalIgnoreCase))
        {
            Navigation.NavigateTo("job-scheduler/jobs/" + route[LEGACY_PREFIX.Length..], replace: true);
            return;
        }

        var previousDialog = _appliedDialog;
        _appliedDialog = (Edit, InstanceId);
        var changed = previousDialog != _appliedDialog;
        if (changed) _openedRouteDialog = false;
        var jobId = new JobId(OwnerKey, JobKey);
        if (PageState?.JobId == jobId)
        {
            if (changed && (previousDialog.Edit == "cron" || previousDialog.InstanceId is not null))
            {
                var state = PageState;
                var previous = _dialogs;
                _dialogs = null;
                if (previous is not null) await previous.DisposeAsync();
                if (!_disposed && ReferenceEquals(PageState, state) && _dialogs is null)
                    _dialogs = new(ProduceDialog, CompleteDialogAsync);
            }
            return;
        }
        try { await _lifetime.RunAsync(_ => ReplaceStateAsync(jobId)); }
        catch (OperationCanceledException) when (_disposed) { }
    }

    private async Task ReplaceStateAsync(JobId jobId)
    {
        _openedRouteDialog = false;
        var version = Interlocked.Increment(ref _stateVersion);
        var previousState = PageState;
        var previousHandler = _stateChangedHandler;
        var previousDialogs = _dialogs;
        PageState = null;
        _stateChangedHandler = null;
        _dialogs = null;
        _commandAdmission = null;
        await RetireRouteAsync(previousState, previousHandler, previousDialogs);
        if (!IsCurrentStateVersion(version)) return;

        var state = PageStateFactory.Create(jobId);
        var dialogs = new SchedulerDialogSession<DetailDialogRequest>(ProduceDialog, CompleteDialogAsync);
        Func<Task> changed = () => HandleStateChangedAsync(state, version);
        state.Changed += changed;
        if (!IsCurrentStateVersion(version))
        {
            await RetireRouteAsync(state, changed, dialogs);
            return;
        }
        PageState = state;
        _stateChangedHandler = changed;
        _dialogs = dialogs;
        try { await state.InitializeAsync(); }
        catch (OperationCanceledException) when (!IsCurrentStateVersion(version) || !ReferenceEquals(PageState, state)) { }
        if (!IsCurrentStateVersion(version) || !ReferenceEquals(PageState, state))
        {
            if (ReferenceEquals(PageState, state))
            {
                PageState = null;
                _stateChangedHandler = null;
                _dialogs = null;
            }
            await RetireRouteAsync(state, changed, dialogs);
        }
    }

    private Task OpenScheduleInspectorAsync()
    {
        if (_disposed) return Task.CompletedTask;
        var url = Navigation.GetUriWithQueryParameters(new Dictionary<string, object?> { ["view"] = "schedule", ["edit"] = "cron" });
        if (url != Navigation.Uri) { Navigation.NavigateTo(url); return Task.CompletedTask; }
        return OpenDialogAsync(DetailDialogKind.Schedule);
    }
    private Task OpenPolicyAsync() => OpenDialogAsync(DetailDialogKind.Policy);
    private Task OpenTriggerAsync() => OpenDialogAsync(DetailDialogKind.Trigger);
    private Task OpenExecutionDetailsAsync(string instanceId)
    {
        if (!_disposed && !string.IsNullOrWhiteSpace(instanceId))
            Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("instanceId", instanceId));
        return Task.CompletedTask;
    }

    private Task OpenDialogAsync(DetailDialogKind kind, string? instanceId = null)
    {
        var state = PageState;
        var dialogs = _dialogs;
        if (_disposed || state?.Summary is not { } summary || dialogs is null || state.IsMutating || _commandAdmission is not null)
            return Task.CompletedTask;
        if (kind == DetailDialogKind.Trigger && (!summary.Definition.IsPresent || summary.Definition.IsDisabled)) return Task.CompletedTask;
        if (kind == DetailDialogKind.Schedule && summary.Definition.Declaration.JobType != JobType.Recurring) return Task.CompletedTask;
        return dialogs.OpenAsync(new(state, _stateVersion, summary, state.ObservedAtUtc, kind, instanceId));
    }

    private MoDialogSession ProduceDialog(DetailDialogRequest request) => request.Kind switch
    {
        DetailDialogKind.Execution => ExecutionDetailDialogLauncher.Open(Dialogs, L, request.InstanceId!),
        DetailDialogKind.Policy or DetailDialogKind.Schedule => Dialogs.Open<JobPolicyDialog>(L[request.Kind == DetailDialogKind.Schedule ? "Workspace:EditCron" : "Policy:Title"],
            new Dictionary<string, object?> {
                [nameof(JobPolicyDialog.Definition)] = request.Summary.Definition,
                [nameof(JobPolicyDialog.OperationalSummary)] = request.Summary,
                [nameof(JobPolicyDialog.ObservedAtUtc)] = request.ObservedAtUtc,
                [nameof(JobPolicyDialog.ScheduleOnly)] = request.Kind == DetailDialogKind.Schedule
            }),
        DetailDialogKind.Trigger => Dialogs.Open<JobTriggerDialog>(L["Trigger:Title"],
            new Dictionary<string, object?> { [nameof(JobTriggerDialog.Definition)] = request.Summary.Definition }),
        _ => throw new ArgumentOutOfRangeException(nameof(request))
    };

    private async Task CompleteDialogAsync(DetailDialogRequest request, MoDialogOutcome result)
    {
        if (!IsCurrentStateVersion(request.Version) || !ReferenceEquals(PageState, request.State)) return;
        if (request.Kind == DetailDialogKind.Schedule && Edit == "cron") Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("edit", (string?)null), replace: true);
        var refresh = request.Kind == DetailDialogKind.Execution;
        if (refresh && InstanceId == request.InstanceId) ClearExecutionRoute();
        if (request.Kind is DetailDialogKind.Policy or DetailDialogKind.Schedule && result is { Accepted: true, Value: not null })
        {
            Notifications.Publish(L["Policy:Saved"], MoNoticeKind.Success);
            refresh = true;
        }
        if (request.Kind == DetailDialogKind.Trigger && result is { Accepted: true, Value: JobExecutionSummary execution })
        {
            Notifications.Publish(L["Trigger:Queued", execution.InstanceId], MoNoticeKind.Success);
            refresh = true;
        }
        if (refresh)
        {
            try { await request.State.RefreshAsync(); }
            catch (OperationCanceledException) when (!IsCurrentStateVersion(request.Version) || !ReferenceEquals(PageState, request.State)) { }
        }
    }

    private Task RefreshAsync() => RunCommandAsync(static state => state.RefreshAsync());

    private Task ToggleDisabledAsync() => RunCommandAsync(async state =>
    {
        if (state.Summary is not { } summary) return;
        var operatorPaused = JobSchedulerUiPresentation.IsOperatorPaused(summary);
        var manualSuppressed = JobSchedulerUiPresentation.IsManualSuppressed(summary);
        if (!operatorPaused && manualSuppressed)
        {
            Notifications.Publish(L["Catalog:Messages:PauseUnavailableManual"], MoNoticeKind.Info);
            return;
        }
        var disabled = !operatorPaused;
        var result = await state.SetDisabledAsync(disabled);
        if (_disposed || !ReferenceEquals(PageState, state)) return;
        var error = result;
        if (result.IsFailure())
        {
            Notifications.Publish(error.DisplayMessage(L) ?? L["Catalog:Messages:UpdateFailed"], MoNoticeKind.Error);
            return;
        }
        var message = !disabled && manualSuppressed ? L["Catalog:Messages:ResumedManualRemains"]
            : disabled ? L["Catalog:Messages:Paused"] : L["Catalog:Messages:Resumed"];
        Notifications.Publish(message, !disabled && manualSuppressed ? MoNoticeKind.Info : MoNoticeKind.Success);
    });

    private Task RunRecurringNowAsync() => RunCommandAsync(async state =>
    {
        if (state.Summary is not { Definition.IsPresent: true }) return;
        var result = await state.RunRecurringNowAsync();
        if (_disposed || !ReferenceEquals(PageState, state)) return;
        var error = result.WithoutData();
        var execution = result.Data;
        if (result.IsFailure() || execution is null)
        {
            Notifications.Publish(error.DisplayMessage(L) ?? L["Catalog:Messages:RunFailed"], MoNoticeKind.Error);
            return;
        }
        Notifications.Publish(L["Catalog:Messages:Queued", execution.InstanceId], MoNoticeKind.Success);
        await state.RefreshAsync();
    });

    private async Task RunCommandAsync(Func<JobDefinitionDetailPageState, Task> command)
    {
        var state = PageState;
        if (_disposed || state is null || _commandAdmission is not null || state.IsLoading || state.IsMutating) return;
        var admission = new object();
        _commandAdmission = admission;
        try { await _lifetime.RunAsync(_ => command(state)); }
        catch (OperationCanceledException) when (_disposed || !ReferenceEquals(PageState, state)) { }
        finally { if (ReferenceEquals(_commandAdmission, admission)) _commandAdmission = null; }
    }

    private async Task HandleStateChangedAsync(JobDefinitionDetailPageState state, int version)
    {
        if (!IsCurrentStateVersion(version) || !ReferenceEquals(PageState, state)) return;
        try
        {
            await _lifetime.RunAsync(_ => InvokeAsync(() =>
            {
                if (IsCurrentStateVersion(version) && ReferenceEquals(PageState, state)) StateHasChanged();
            }));
        }
        catch (OperationCanceledException) when (_disposed) { }
    }

    private bool IsCurrentStateVersion(int version) => !_disposed && version == Volatile.Read(ref _stateVersion);


    private static async Task RetireRouteAsync(JobDefinitionDetailPageState? state, Func<Task>? changed,
        SchedulerDialogSession<DetailDialogRequest>? dialogs)
    {
        if (state is not null && changed is not null) state.Changed -= changed;
        var failures = new List<Exception>();
        Task? dialogRetirement = null;
        Task? stateRetirement = null;
        if (dialogs is not null)
        {
            try { dialogRetirement = dialogs.DisposeAsync().AsTask(); }
            catch (Exception exception) { failures.Add(exception); }
        }
        if (state is not null)
        {
            try { stateRetirement = state.DisposeAsync().AsTask(); }
            catch (Exception exception) { failures.Add(exception); }
        }
        // Start both owners before draining: an admitted dialog callback may already be refreshing the state.
        foreach (var retirement in new[] { dialogRetirement, stateRetirement })
        {
            if (retirement is null) continue;
            try { await retirement; }
            catch (Exception exception) { failures.Add(exception); }
        }
        if (failures.Count != 0) throw new AggregateException("Job definition route retirement failed.", failures);
    }

    /// <summary>Retires the route, closes and drains native dialogs, and observes every admitted page operation exactly once.</summary>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        lock (_disposeGate)
        {
            if (_retirement is not null) return new(_retirement.Task);
            _disposed = true;
            Interlocked.Increment(ref _stateVersion);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion;
        }
        _ = CompleteRetirementAsync(completion);
        return new(completion.Task);
    }

    private async Task CompleteRetirementAsync(TaskCompletionSource completion)
    {
        var state = PageState;
        var changed = _stateChangedHandler;
        var dialogs = _dialogs;
        PageState = null;
        _stateChangedHandler = null;
        _dialogs = null;
        var lifetime = _lifetime.RetireAsync(static () => { }).AsTask();
        var failures = new List<Exception>();
        try { await RetireRouteAsync(state, changed, dialogs); }
        catch (Exception exception) { failures.Add(exception); }
        try { await lifetime; }
        catch (Exception exception) { failures.Add(exception); }
        if (failures.Count == 0) completion.TrySetResult();
        else completion.TrySetException(new AggregateException("Job definition page retirement failed.", failures));
    }

    private enum DetailDialogKind { Policy, Schedule, Trigger, Execution }
    private sealed record DetailDialogRequest(JobDefinitionDetailPageState State, int Version,
        JobOperationalSummary Summary, DateTimeOffset? ObservedAtUtc, DetailDialogKind Kind, string? InstanceId);
}
