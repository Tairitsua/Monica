using Microsoft.AspNetCore.Components;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.UI.State;
using Monica.JobScheduler.UI.Support;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.Components;

public partial class JobDefinitionCleanupContent
{
    /// <summary>Gets the exact owner filter.</summary>
    [Parameter] public string? Owner { get; set; }
    /// <summary>Gets the name or key search.</summary>
    [Parameter] public string? Search { get; set; }
    /// <summary>Gets the readiness filter.</summary>
    [Parameter] public string? State { get; set; }
    /// <summary>Gets the one-based inventory page.</summary>
    [Parameter] public int? Page { get; set; }
    /// <summary>Gets the route-owned evidence owner.</summary>
    [Parameter] public string? InspectOwner { get; set; }
    /// <summary>Gets the route-owned evidence key.</summary>
    [Parameter] public string? InspectJob { get; set; }

    [CascadingParameter] private SchedulerWorkspace? Workspace { get; set; }

    private JobDefinitionCleanupPageState? _state;
    private JobDefinitionCleanupQuery? _loadedQuery;
    private JobId? _inspectedId;
    private const int PAGE_SIZE = 20;
    private bool _disposed;
    private bool _includeQueued;
    private bool HasQueue => _state?.Snapshot?.Counts.GetValueOrDefault(JobDefinitionCleanupState.Queued) > 0;

    private Task? _retirement;
    private SchedulerDialogSession<JobId[]>? _cleanupDialog;
    private SchedulerDialogSession<string>? _ownerDialog;
    private JobDefinitionCleanupQuery Query => new()
    {
        OwnerKey = Owner, SearchText = Search, PageNumber = Page is > 0 and <= (1 + int.MaxValue / PAGE_SIZE) ? Page.Value : 1, PageSize = PAGE_SIZE,
        State = Enum.TryParse<JobDefinitionCleanupState>(State, true, out var state)
            && DefinitionCleanupPresentation.States.Contains(state) ? state : null
    };
    private bool IsInspecting => InspectOwner is not null && InspectJob is not null && _state?.IsAuthorized == true;
    private JobDefinitionCleanupItem? Inspected => _state?.Inspection?.Id == _inspectedId ? _state?.Inspection : null;

    protected override async Task OnInitializedAsync()
    {
        _state = Factory.Create();
        _state.Changed += ChangedAsync;
        _cleanupDialog = new(OpenCleanupDialog, CompletedAsync);
        _ownerDialog = new(OpenOwnerDialog, CompletedAsync);
        await _state.CheckAccessAsync();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_state is null || _disposed) return;
        var query = Query;
        if (_loadedQuery != query)
        {
            _loadedQuery = query;
            if (!await RefreshPageAsync(query)) return;
        }
        JobId? id = InspectOwner is not null && InspectJob is not null ? new(InspectOwner, InspectJob) : null;
        if (id == _inspectedId) return;
        _inspectedId = id;
        _state.CloseInspection();
        if (id is { } exact) await _state.InspectAsync(exact);
    }

    private Task ChangedAsync() => _disposed ? Task.CompletedTask : InvokeAsync(async () =>
    {
        if (_disposed) return;
        StateHasChanged();
        // Filtered or stale counts cannot speak for the entire retained scope.
        if (Workspace is { } workspace)
        {
            var ready = _state is { IsAuthorized: true, IsStale: false, Snapshot: { } snapshot }
                && Owner is null && string.IsNullOrWhiteSpace(Search)
                ? (int?)snapshot.Counts.GetValueOrDefault(JobDefinitionCleanupState.Ready) : null;
            await workspace.ReportNavBadgeAsync(ready);
        }
    });
    private async Task RefreshAsync()
    {
        if (_state is null || _disposed) return;
        if (!await RefreshPageAsync(Query)) return;
        if (_inspectedId is { } id) await _state.InspectAsync(id);
    }
    private async Task<bool> RefreshPageAsync(JobDefinitionCleanupQuery query)
    {
        await _state!.RefreshAsync(query);
        if (_disposed || _loadedQuery != query) return false;
        if (_state is { IsStale: false, Snapshot: { } snapshot })
        {
            if (!HasQueue) _includeQueued = false;
            var last = 1 + Math.Max(0, snapshot.TotalCount - 1) / PAGE_SIZE;
            if (query.PageNumber > last)
            {
                Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("page", last), replace: true);
                return false;
            }
        }
        return true;
    }

    private void ChangeOwner(string? value) => Navigate(new() { ["owner"] = value == string.Empty ? null : value, ["page"] = null });
    private void FilterState(JobDefinitionCleanupState? value) => Navigate(new() { ["state"] = value?.ToString(), ["page"] = null });
    private void ChangePage(int page) => Navigate(new() { ["page"] = page });
    private void ResetFilters() => Navigate(new() { ["owner"] = null, ["q"] = null, ["state"] = null, ["page"] = null });
    private void SearchChanged(string value) => Navigate(new() { ["q"] = string.IsNullOrWhiteSpace(value) ? null : value, ["page"] = null });
    private void Inspect(JobDefinitionCleanupSnapshot snapshot, JobId id)
    {
        if (_state?.Shows(snapshot) == true)
            Navigate(new() { ["inspectOwner"] = id.OwnerKey, ["inspectJob"] = id.JobKey });
    }
    private void InspectorVisibilityChanged(bool open)
    {
        if (!open && !_disposed) Navigate(new() { ["inspectOwner"] = null, ["inspectJob"] = null });
    }
    private void Navigate(Dictionary<string, object?> values) => Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(values));
    private void SelectReady(JobDefinitionCleanupSnapshot snapshot)
    {
        if (_state?.Shows(snapshot) == true) _state.SelectReadyPage(_includeQueued);
    }
    private void ClearSelection(JobDefinitionCleanupPageState.CleanupSelection selection)
    {
        if (_state?.Matches(selection) == true) _state.ClearSelection();
    }
    private void Toggle(JobDefinitionCleanupSnapshot snapshot, JobId id, bool selected)
    {
        if (_state?.Shows(snapshot) == true) _state.Toggle(id, selected);
    }
    private bool? PageSelection => _state?.Snapshot is { Items.Count: > 0 } snapshot
        ? snapshot.Items.Any(item => _state.CanRemove(item.Id)) && snapshot.Items.All(item => !_state.CanRemove(item.Id) || _state.Selected.Contains(item.Id)) ? true
        : snapshot.Items.Any(item => _state.Selected.Contains(item.Id)) ? null : false : false;
    private void TogglePage(JobDefinitionCleanupPageState.CleanupSelection selection)
    {
        if (_state is not { CanWrite: true, Snapshot: { } snapshot } state || !state.Matches(selection)) return;
        var select = PageSelection != true;
        foreach (var item in snapshot.Items) state.Toggle(item.Id, select);
    }
    private string RowClass(JobDefinitionCleanupItem item) => _state?.Selected.Contains(item.Id) == true ? "cleanup-row is-selected" : "cleanup-row";
    private string Label(JobDefinitionCleanupState state) => DefinitionCleanupPresentation.Label(L, state);
    private string Reason(JobDefinitionCleanupState state) => DefinitionCleanupPresentation.Reason(L, state);
    private static string Name(JobDefinitionCleanupItem item) => item.Definition?.EffectiveConfiguration.JobName ?? item.Id.JobKey;
    private int Added(JobDefinitionCleanupItem item) => item.CanRemove(_includeQueued) ? item.QueuedCount : 0;

    private string Finding(IReadOnlyList<JobDefinitionCleanupItem> shown)
    {
        if (shown.Count == 0) return L["Cleanup:NoneShown"];
        var history = shown.Sum(item => item.HistoryCount);
        var cancellations = shown.Sum(item => (long)item.QueuedCount);
        return cancellations > 0 ? L["Cleanup:Projection", history, cancellations]
            : history > 0 ? L["Cleanup:Baseline", history] : L["Cleanup:NoHistory"];
    }

    private string ShortReason(JobDefinitionCleanupItem item) => item.State switch
    {
        JobDefinitionCleanupState.Queued => L[_includeQueued ? "Cleanup:CancelShort" : "Cleanup:QueuedCount", item.QueuedCount],
        JobDefinitionCleanupState.Running when item.RunningCount > 0 => L["Cleanup:RunningCount", item.RunningCount],
        JobDefinitionCleanupState.Running => L["Cleanup:LeaseCount", item.ActiveLeaseCount],
        _ => Label(item.State)
    };

    private string ColumnLabel(JobDefinitionCleanupItem item, bool selected) =>
        L[selected ? "Cleanup:SelectedColumn" : "Cleanup:Column", Name(item), item.Id.OwnerKey, Label(item.State),
            ShortReason(item), L[item.CanRemove(_includeQueued) ? "Cleanup:RemoveLegend" : "Cleanup:KeepLegend"], item.HistoryCount + Added(item)];

    private string Timestamp(JobDefinitionCleanupItem item) =>
        (item.Definition?.IsPresent == true ? item.Definition.LastObservedAtUtc : item.Definition?.AbsentSinceUtc) is { } instant
            ? Clock.FormatTimestamp(instant) : L["Cleanup:Unknown"];

    private Task PreviewSelectionAsync(JobDefinitionCleanupPageState.CleanupSelection selection) =>
        _state is { CanWrite: true } state && selection.Targets.Length > 0 && state.Matches(selection)
            ? _cleanupDialog!.OpenAsync(selection.Targets) : Task.CompletedTask;
    private Task RetireOwnerAsync(string owner) => IsInspecting && Inspected?.Id.OwnerKey == owner
        && _state is { CanRetireInspection: true, IsStale: false, Busy: false }
        ? _ownerDialog!.OpenAsync(owner) : Task.CompletedTask;
    private Task PreviewItemAsync(JobId id) => IsInspecting && Inspected?.Id == id
        && _state is { CanRemoveInspection: true, IsStale: false, Busy: false }
        ? _cleanupDialog!.OpenAsync([id]) : Task.CompletedTask;

    private MoDialogSession OpenCleanupDialog(JobId[] ids) => Dialogs.Open<DefinitionCleanupDialog>(L["Cleanup:Preview"],
        new Dictionary<string, object?> {
            [nameof(DefinitionCleanupDialog.Ids)] = ids,
            [nameof(DefinitionCleanupDialog.Outside)] = ids.Except(_state!.Snapshot!.Items.Select(item => item.Id)).ToHashSet(),
            [nameof(DefinitionCleanupDialog.OperationError)] = (Func<string?>)(() => _state?.OperationError),
            [nameof(DefinitionCleanupDialog.Preview)] = (Func<IReadOnlyList<JobId>, bool, Task<JobDefinitionCleanupPlan?>>)_state!.PreviewAsync,
            [nameof(DefinitionCleanupDialog.Apply)] = (Func<JobDefinitionCleanupPlan, Task<JobDefinitionMaintenanceResult?>>)_state.RemoveAsync
        });

    private MoDialogSession OpenOwnerDialog(string owner) => Dialogs.Open<OwnerRetirementDialog>(L["Cleanup:RetireTitle"],
        new Dictionary<string, object?> {
            [nameof(OwnerRetirementDialog.Owner)] = owner,
            [nameof(OwnerRetirementDialog.OperationError)] = (Func<string?>)(() => _state?.OperationError),
            [nameof(OwnerRetirementDialog.Preview)] = (Func<string, Task<JobOwnerRetirementPreview?>>)_state!.PreviewRetirementAsync,
            [nameof(OwnerRetirementDialog.Apply)] = (Func<JobOwnerRetirementPreview, Task<JobDefinitionMaintenanceResult?>>)_state.RetireAsync
        });

    private async Task CompletedAsync<T>(T request, MoDialogOutcome result)
    {
        if (_disposed || !result.Accepted) return;
        InspectorVisibilityChanged(false);
        await RefreshAsync();
    }

    /// <summary>Retires both dialog producers and state before draining either side of the route.</summary>
    public ValueTask DisposeAsync()
    {
        if (_retirement is not null) return new(_retirement);
        _disposed = true;
        if (_state is not null) _state.Changed -= ChangedAsync;
        var state = _state?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var cleanup = _cleanupDialog?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var owner = _ownerDialog?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        _retirement = Task.WhenAll(state, cleanup, owner);
        return new(_retirement);
    }
}
