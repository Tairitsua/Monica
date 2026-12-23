using Monica.UI.Hosting;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Support;

namespace Monica.JobScheduler.UI.Components;

/// <summary>Presents a server-backed execution ledger with grouped evidence, native pagination, and one native sort selection.</summary>
/// <remarks>
/// The parent owns query intent, authorization, accepted-snapshot evidence, and modal sessions. Server requests,
/// callbacks, and public reload operations are reserved before invocation and drained by shared retirement.
/// Rows are keyed by instance ID. Actions capture immutable records from the current page.
/// A cancellation opener remains focusable on its presentation row after the record becomes terminal; its
/// aria-disabled state and handler guard prohibit another cancellation while native dialogs restore focus.
/// </remarks>
public partial class ExecutionOperationalTable : IAsyncDisposable
{
    /// <summary>Gets whether the interval uses completion time instead of recorded time.</summary>
    [Parameter] public bool ShowCompletedTime { get; set; }

    private string TimeColumn => L[ShowCompletedTime ? "Workspace:CompletedTime" : "Workspace:RecordedTime"];

    private DateTimeOffset? RowTimestamp(JobExecutionSummary execution) => ShowCompletedTime
        ? execution.CompletedAtUtc : execution.CreatedAtUtc;

    private (string Label, DateTimeOffset? Value)? SecondaryTime(JobExecutionSummary execution)
    {
        var primary = ShowCompletedTime ? JobExecutionSortField.CompletedAtUtc : JobExecutionSortField.CreatedAtUtc;
        if (_sortField == primary)
            return !ShowCompletedTime && execution.RecurringOccurrenceUtc is { } occurrence
                ? (L["Workspace:Planned"].Value, occurrence) : null;
        return (FormatSortField(_sortField), _sortField switch
        {
            JobExecutionSortField.AvailableAtUtc => execution.AvailableAtUtc,
            JobExecutionSortField.StartedAtUtc => execution.StartedAtUtc,
            JobExecutionSortField.CompletedAtUtc => execution.CompletedAtUtc,
            _ => execution.CreatedAtUtc
        });
    }

    [Inject] private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;
    [Inject] private TimeProvider TimeProvider { get; set; } = null!;
    [Inject] private SchedulerTimePresentation TimePresentation { get; set; } = null!;

    /// <summary>Gets or sets the authorized query delegate. Each call receives copied native page and selected sort values.</summary>
    [Parameter, EditorRequired]
    public Func<ExecutionPageRequest, CancellationToken, Task<QueryResult<JobExecutionSummary>>> ServerData { get; set; } = null!;
    /// <summary>Gets or sets the filters rendered within this ledger's painted surface.</summary>
    [Parameter] public RenderFragment? FilterContent { get; set; }
    /// <summary>Gets or sets the total records from the accepted matching query. Unknown totals are suppressed until a snapshot exists.</summary>
    [Parameter] public int TotalCount { get; set; }
    /// <summary>Gets or sets whether the parent holds a successful snapshot for the current logical query, including a genuine empty result.</summary>
    [Parameter] public bool HasLoadedSnapshot { get; set; }
    /// <summary>Gets or sets whether the latest query attempt failed. Retained same-query records remain the parent's explicit stale evidence.</summary>
    [Parameter] public bool IsQueryFailed { get; set; }
    /// <summary>Gets or sets the accepted snapshot's actual observation instant. No current-clock observation is fabricated.</summary>
    [Parameter] public DateTimeOffset? ObservedAtUtc { get; set; }
    /// <summary>Gets the maximum elapsed duration from this accepted page, for its relative duration bars.</summary>
    [Parameter] public TimeSpan? MaximumPageDuration { get; set; }
    /// <summary>Gets the exact instance currently selected in the parent-owned inspector.</summary>
    [Parameter] public string? SelectedInstanceId { get; set; }
    /// <summary>Gets the page and ordering from the active route.</summary>
    [Parameter, EditorRequired] public ExecutionPageRequest Request { get; set; }
    /// <summary>Asks the route owner to persist a changed page or ordering before reading.</summary>
    [Parameter, EditorRequired] public EventCallback<ExecutionPageRequest> RequestChanged { get; set; }
    /// <summary>Gets or sets native page-size choices. Defaults are 10, 20, 50, and 100 records.</summary>
    [Parameter] public int[] PageSizeOptions { get; set; } = [10, 20, 50, 100];
    /// <summary>Gets or sets the owner's query-loading state, which disables refresh and sort controls.</summary>
    [Parameter] public bool IsLoading { get; set; }
    /// <summary>Gets or sets the owner's nonmodal command-disable state.</summary>
    /// <remarks>Keep false throughout native modal opening, result observation, and modal mutations so native focus can restore to the opener. The parent rejects duplicate commands through its session owner.</remarks>
    [Parameter] public bool CommandsDisabled { get; set; }
    /// <summary>Receives the exact immutable clicked record for an inspector request. Identifiers are never trimmed or reconstructed.</summary>
    [Parameter] public EventCallback<JobExecutionSummary> InspectRequested { get; set; }
    /// <summary>Receives the exact immutable clicked nonterminal record for a cancellation request. Confirmation and mutation are parent-owned.</summary>
    [Parameter] public EventCallback<JobExecutionSummary> RequestCancellation { get; set; }
    /// <summary>Gets or sets optional successful-empty text. Null uses the localized no-match message.</summary>
    [Parameter] public string? EmptyText { get; set; }

    private readonly OperationLifetime _operations = new();
    private readonly HashSet<string> _retainedOpeners = new(StringComparer.Ordinal);
    private SchedulerPaging<JobExecutionSummary> _paging = null!;
    private JobExecutionSortField _sortField = JobExecutionSortField.CreatedAtUtc;
    private bool _sortDescending = true;
    private Task? _elapsedClock;
    private DateTimeOffset? _tick;
    private bool HasRunningRows => HasLoadedSnapshot && !IsQueryFailed &&
        _paging.Rows.Any(row => row.State == JobExecutionState.Running);
    private DateTimeOffset? DurationInstant => !IsQueryFailed && _tick > ObservedAtUtc ? _tick : ObservedAtUtc;

    /// <inheritdoc />
    protected override void OnInitialized() =>
        _paging = new(_operations, Request.Size, (page, token) =>
            ServerData(new(page.Number, page.Size, _sortField, _sortDescending), token));

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender) return ReloadAsync(Request);
        if (HasRunningRows && _elapsedClock is not { IsCompleted: false })
            _elapsedClock = _operations.RunAsync(TickAsync);
        return Task.CompletedTask;
    }

    // Advance elapsed labels only. The accepted rows, bucket examples and captured time stay fixed.
    private async Task TickAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), TimeProvider);
        while (await timer.WaitForNextTickAsync(token))
        {
            if (_operations.IsRetired || !HasRunningRows) return;
            _tick = TimeProvider.GetUtcNow();
            StateHasChanged();
        }
    }

    /// <summary>Reloads the current page and observes the actual server operation.</summary>
    public Task ReloadAsync() => NavigateAsync(_paging.Current);

    /// <summary>Loads a route-owned page, including a restored Back or Forward selection.</summary>
    public Task ReloadAsync(ExecutionPageRequest request)
    {
        _sortField = request.SortField;
        _sortDescending = request.SortDescending;
        return NavigateAsync(new(request.Number, request.Size));
    }

    private Task ChangePageAsync(SchedulerPage page) =>
        RequestChanged.InvokeAsync(new(page.Number, page.Size, _sortField, _sortDescending));

    private async Task NavigateAsync(SchedulerPage page)
    {
        if (_operations.IsRetired) return;
        var load = _paging.LoadAsync(page);
        if (!load.IsCompleted) StateHasChanged();
        await load;
        if (_operations.IsRetired) return;
        _retainedOpeners.RemoveWhere(id => !_paging.Rows.Any(row => row.InstanceId == id));
        StateHasChanged();
    }

    private Task ChangeSortFieldAsync(JobExecutionSortField field) =>
        RequestChanged.InvokeAsync(new(1, _paging.Current.Size, field, _sortDescending));

    private Task ToggleSortDirectionAsync() =>
        RequestChanged.InvokeAsync(new(1, _paging.Current.Size, _sortField, !_sortDescending));

    private Task InspectAsync(long revision, JobExecutionSummary execution)
    {
        if (CommandsDisabled || !_paging.IsCurrent(revision)) return Task.CompletedTask;
        var callback = InspectRequested;
        return OwnUiOperationAsync(_ => callback.InvokeAsync(execution));
    }

    private Task RequestCancellationAsync(long revision, JobExecutionSummary execution)
    {
        if (CommandsDisabled || !_paging.IsCurrent(revision) || execution.IsTerminal || !_paging.Rows.Any(row =>
                row.InstanceId == execution.InstanceId && row.State == JobExecutionState.Running &&
                row.CancellationRequestedAtUtc is null))
            return Task.CompletedTask;
        var callback = RequestCancellation;
        return OwnUiOperationAsync(_ =>
        {
            if (!_operations.TryApply(() => _retainedOpeners.Add(execution.InstanceId))) return Task.CompletedTask;
            return callback.InvokeAsync(execution);
        });
    }

    private async Task OwnUiOperationAsync(Func<CancellationToken, Task> operation)
    {
        if (_operations.IsRetired) return;
        try { await _operations.RunAsync(operation); }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    private string FormatSortField(JobExecutionSortField field) => L[$"Executions:Sort:{field}"];
    private string FormatDuration(JobExecutionSummary execution) => DurationInstant is { } observed
        ? TimePresentation.FormatExecutionDuration(execution, observed)
        : L["Common:NotAvailable"];

    private string? DurationWidth(JobExecutionSummary execution)
    {
        if (DurationInstant is not { } observed || MaximumPageDuration is not { } maximum
            || SchedulerTimePresentation.GetExecutionDuration(execution, observed) is not { } duration) return null;
        var percent = maximum > TimeSpan.Zero ? Math.Clamp(duration.TotalMilliseconds / maximum.TotalMilliseconds * 100, 0, 100) : 0;
        return percent.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _operations.RetireAsync(_retainedOpeners.Clear);
}
