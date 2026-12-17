using Monica.UI.Hosting;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Support;

namespace Monica.JobScheduler.UI.UIJobScheduler.Components;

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
    /// <summary>Gets whether the accepted query uses terminal completion rather than planned or recorded time.</summary>
    [Parameter] public bool ShowCompletedTime { get; set; }

    private string TimeColumn => L[ShowCompletedTime ? "Workspace:CompletedTime" : "Executions:Columns:PlannedOrRecorded"];

    private DateTimeOffset? RowTimestamp(JobExecutionSummary execution) => ShowCompletedTime
        ? execution.CompletedAtUtc : execution.RecurringOccurrenceUtc ?? execution.CreatedAtUtc;

    [Inject] private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;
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
    /// <summary>Gets or sets the configured initial page size. The default is 20 records.</summary>
    [Parameter] public int PageSize { get; set; } = 20;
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

    /// <inheritdoc />
    protected override void OnInitialized() =>
        _paging = new(_operations, PageSize, (page, token) =>
            ServerData(new(page.Number, page.Size, _sortField, _sortDescending), token));

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender ? ReloadAsync() : Task.CompletedTask;

    /// <summary>Reloads the current page and observes the actual server operation.</summary>
    public Task ReloadAsync() => NavigateAsync(_paging.Current);

    /// <summary>Reloads the first page after a filter change, keeping the selected page size.</summary>
    public Task ReloadFromFirstPageAsync() => NavigateAsync(new(1, _paging.Current.Size));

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

    private Task ChangeSortFieldAsync(JobExecutionSortField field)
    {
        _sortField = field;
        return ReloadFromFirstPageAsync();
    }

    private Task ToggleSortDirectionAsync()
    {
        _sortDescending = !_sortDescending;
        return ReloadFromFirstPageAsync();
    }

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
    private string FormatDuration(JobExecutionSummary execution) => ObservedAtUtc is { } observed
        ? TimePresentation.FormatExecutionDuration(execution, observed)
        : L["Common:NotAvailable"];

    private string? DurationWidth(JobExecutionSummary execution)
    {
        if (ObservedAtUtc is not { } observed || MaximumPageDuration is not { } maximum
            || SchedulerTimePresentation.GetExecutionDuration(execution, observed) is not { } duration) return null;
        var percent = maximum > TimeSpan.Zero ? Math.Clamp(duration.TotalMilliseconds / maximum.TotalMilliseconds * 100, 0, 100) : 0;
        return percent.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _operations.RetireAsync(_retainedOpeners.Clear);
}
