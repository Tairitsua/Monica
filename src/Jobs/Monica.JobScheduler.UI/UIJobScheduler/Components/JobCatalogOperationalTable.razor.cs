using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.State;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;
using Monica.JobScheduler.UI.UIJobScheduler.Shared;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.UIJobScheduler.Components;

/// <summary>
/// Presents one server-backed operational catalog page with native sorting, paging, and batched Cron descriptions.
/// </summary>
public partial class JobCatalogOperationalTable : IAsyncDisposable
{
    [Inject]
    private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;

    [Inject]
    private TimeProvider TimeProvider { get; set; } = null!;

    [Inject]
    private SchedulerTimePresentation TimePresentation { get; set; } = null!;

    [Inject]
    private IJSRuntime JsRuntime { get; set; } = null!;

    [Inject]
    private MoNotifications Notifications { get; set; } = null!;

    [Inject]
    private MoDialogs Dialogs { get; set; } = null!;

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    /// <summary>Gets an optional route-owned inspector callback. Omission retains this table's standalone native inspector.</summary>
    [Parameter] public EventCallback<string> ExecutionSelected { get; set; }

    /// <summary>
    /// Gets the server query used by the native table.
    /// </summary>
    [Parameter, EditorRequired]
    public Func<SchedulerPage, CancellationToken, Task<QueryResult<JobOperationalSummary>>> ServerData { get; set; } = null!;

    /// <summary>
    /// Gets the owner-scoped recurring job identities selected on the visible page.
    /// </summary>
    [Parameter, EditorRequired]
    public IReadOnlySet<JobId> SelectedJobIds { get; set; } = new HashSet<JobId>();

    /// <summary>
    /// Gets the total definitions matching the current filter.
    /// </summary>
    [Parameter]
    public int TotalCount { get; set; }

    /// <summary>
    /// Gets the configured initial table page size.
    /// </summary>
    [Parameter]
    public int PageSize { get; set; } = 20;

    /// <summary>
    /// Gets native table page-size choices.
    /// </summary>
    [Parameter, EditorRequired]
    public int[] PageSizeOptions { get; set; } = [10, 20, 50, 100];

    /// <summary>
    /// Gets whether a catalog mutation is in progress.
    /// </summary>
    [Parameter]
    public bool IsMutating { get; set; }

    /// <summary>
    /// Selects or clears every recurring definition on the visible page.
    /// </summary>
    [Parameter]
    public EventCallback<bool> AllRecurringSelectionChanged { get; set; }

    /// <summary>
    /// Toggles one recurring definition in the batch selection.
    /// </summary>
    [Parameter]
    public EventCallback<JobOperationalSummary> SelectionToggled { get; set; }

    /// <summary>
    /// Pauses or resumes one recurring definition.
    /// </summary>
    [Parameter]
    public EventCallback<JobOperationalSummary> DisabledStateToggled { get; set; }

    /// <summary>
    /// Requests an immediate execution for one definition.
    /// </summary>
    [Parameter]
    public EventCallback<JobOperationalSummary> RunRequested { get; set; }

    /// <summary>Gets or sets the filters rendered inside the registry's painted surface.</summary>
    [Parameter]
    public RenderFragment? FilterContent { get; set; }

    /// <summary>Gets or sets the optional selection toolbar rendered between filters and native rows.</summary>
    [Parameter]
    public RenderFragment? SelectionContent { get; set; }

    /// <summary>Gets or sets whether unavailable query evidence must replace an ordinary empty-result message.</summary>
    [Parameter]
    public bool IsQueryFailed { get; set; }

    /// <summary>Gets or sets the empty-result message. A null value uses the localized no-match message.</summary>
    [Parameter]
    public string? EmptyText { get; set; }

    /// <summary>Gets the standing derived from the accepted catalog capture.</summary>
    [Parameter] public Func<JobOperationalSummary, string>? StandingResolver { get; set; }
    /// <summary>Gets a specific attention reason or secondary explanation from the accepted bounded evidence.</summary>
    [Parameter] public Func<JobOperationalSummary, string?>? StandingDetailResolver { get; set; }
    /// <summary>Gets the semantic tone of the accepted finding, including warning-level overrun and skip signals.</summary>
    [Parameter] public Func<JobOperationalSummary, string>? StandingToneResolver { get; set; }
    private string RowTone(JobOperationalSummary row) => StandingToneResolver?.Invoke(row) ?? StandingTone(CatalogStanding(row));
    private string CatalogStanding(JobOperationalSummary row) => StandingResolver?.Invoke(row) ?? (!row.Definition.IsPresent ? "absent" : row.Definition.IsDisabled ? "paused" : row.LatestExecution?.State == JobExecutionState.Failed ? "attention" : row.Definition.Declaration.JobType == JobType.Triggered ? "ondemand" : "healthy");
    private static string StandingTone(string standing) => standing switch { "attention" => "error", "healthy" => "success", "ondemand" => "primary", _ => "neutral" };
    private readonly OperationLifetime _operations = new();
    private SchedulerPaging<JobOperationalSummary> _paging = null!;
    private ExecutionDialogSession? _dialogs;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Tests the current page's resource-specific policy decision for selection and editing.</summary>
    [Parameter, EditorRequired] public Func<JobOperationalSummary, bool> CanEdit { get; set; } = null!;

    private bool AreAllRecurringSelected
    {
        get
        {
            var recurring = _paging.Rows.Where(CanEdit).ToArray();
            return recurring.Length > 0
                   && recurring.All(summary => SelectedJobIds.Contains(summary.Definition.Id));
        }
    }

    protected override void OnInitialized()
    {
        _paging = new(_operations, PageSize, (page, token) => ServerData(page, token));
        _dialogs = new ExecutionDialogSession(
            instanceId => ExecutionDetailDialogLauncher.Open(Dialogs, L, instanceId),
            ReloadAsync);
    }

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
        StateHasChanged();
    }

    private string GetCronDescription(JobOperationalSummary summary) =>
        CronDescriptionFormatter.DescribeOrNull(summary.Definition.EffectiveConfiguration.Schedule!.CronExpression, L)
        ?? L["Catalog:Cron:Unavailable"];

    private Task DispatchAsync<T>(long revision, EventCallback<T> callback, T value) =>
        !IsMutating && _paging.IsCurrent(revision) ? callback.InvokeAsync(value) : Task.CompletedTask;

    private Task OpenLatestExecutionAsync(long revision, string instanceId) => !_paging.IsCurrent(revision) ? Task.CompletedTask
        : ExecutionSelected.HasDelegate ? ExecutionSelected.InvokeAsync(instanceId)
        : _dialogs is null ? Task.CompletedTask : _dialogs.OpenAsync(instanceId);

    private async Task CopyJobKeyAsync(string jobKey)
    {
        if (IsDisposed) return;
        try { await _operations.RunAsync(token => CopyJobKeyCoreAsync(jobKey, token)); }
        catch (OperationCanceledException) when (IsDisposed) { }
    }

    private async Task CopyJobKeyCoreAsync(string jobKey, CancellationToken cancellationToken)
    {
        bool copied;
        try
        {
            copied = await JsRuntime.InvokeAsync<bool>(
                "MoClipboard.copyText",
                cancellationToken,
                jobKey);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (JSException)
        {
            copied = false;
        }

        if (IsDisposed) return;
        Notifications.Publish(
            copied ? L["Catalog:Actions:CopiedKey"] : L["Catalog:Actions:CopyKeyFailed"],
            copied ? MoNoticeKind.Success : MoNoticeKind.Warning);
    }

    private string GetNextRunStatusLabel(JobOperationalSummary summary) => summary.RecurringScheduleStatus switch
    {
        JobRecurringScheduleStatus.AwaitingSynchronization => L["Catalog:ScheduleStatus:Awaiting"],
        JobRecurringScheduleStatus.Suspended => GetLifecycleLabel(summary),
        JobRecurringScheduleStatus.Exhausted => L["Catalog:ScheduleStatus:Exhausted"],
        _ => L["Catalog:OnDemand"]
    };

    private string GetNextRunTooltip(DateTimeOffset nextOccurrenceUtc)
    {
        var remaining = nextOccurrenceUtc - TimeProvider.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            return L["Catalog:NextRun:DueNow"];
        }

        return L["Catalog:NextRun:In", TimePresentation.FormatDuration(remaining)];
    }

    private string GetLifecycleLabel(JobOperationalSummary summary)
    {
        if (!IsRecurring(summary))
        {
            return summary.Definition.IsDisabled ? L["Catalog:Disabled"] : L["Catalog:Enabled"];
        }

        var operatorPaused = IsOperatorPaused(summary);
        var manualSuppressed = IsManualSuppressed(summary);
        return (operatorPaused, manualSuppressed) switch
        {
            (true, true) => L["Catalog:Lifecycle:OperatorAndManual"],
            (true, false) => L["Catalog:Lifecycle:OperatorPaused"],
            (false, true) => L["Catalog:Lifecycle:ManualSuppressed"],
            _ => summary.RecurringScheduleStatus switch
            {
                JobRecurringScheduleStatus.AwaitingSynchronization => L["Catalog:ScheduleStatus:Awaiting"],
                JobRecurringScheduleStatus.Exhausted => L["Catalog:ScheduleStatus:Exhausted"],
                _ => L["Catalog:Lifecycle:Automatic"]
            }
        };
    }

    private string GetLifecycleDescription(JobOperationalSummary summary)
    {
        if (!IsRecurring(summary))
        {
            return summary.Definition.IsDisabled
                ? L["Catalog:Lifecycle:TriggeredDisabledDescription"]
                : L["Catalog:Lifecycle:TriggeredEnabledDescription"];
        }

        var operatorPaused = IsOperatorPaused(summary);
        var manualSuppressed = IsManualSuppressed(summary);
        return (operatorPaused, manualSuppressed) switch
        {
            (true, true) => L["Catalog:Lifecycle:OperatorAndManualDescription"],
            (true, false) => L["Catalog:Lifecycle:OperatorPausedDescription"],
            (false, true) => L["Catalog:Lifecycle:ManualSuppressedDescription"],
            _ => summary.RecurringScheduleStatus switch
            {
                JobRecurringScheduleStatus.AwaitingSynchronization =>
                    L["Catalog:Lifecycle:AwaitingDescription"],
                JobRecurringScheduleStatus.Exhausted => L["Catalog:Lifecycle:ExhaustedDescription"],
                _ => L["Catalog:Lifecycle:AutomaticDescription"]
            }
        };
    }

    private string GetToggleDisabledLabel(JobOperationalSummary summary) =>
        IsOperatorPaused(summary) ? L["Catalog:Actions:Resume"] : L["Catalog:Actions:Pause"];

    private string GetToggleDisabledTooltip(JobOperationalSummary summary) =>
        JobSchedulerUiPresentation.IsManualOnlySuppressed(summary)
            ? L["Catalog:Actions:PauseUnavailableManual"]
            : GetToggleDisabledLabel(summary);

    private static bool IsOperatorPaused(JobOperationalSummary summary) =>
        JobSchedulerUiPresentation.IsOperatorPaused(summary);

    private static bool IsManualSuppressed(JobOperationalSummary summary) =>
        JobSchedulerUiPresentation.IsManualSuppressed(summary);

    private static bool IsRecurring(JobOperationalSummary summary) =>
        summary.Definition.Declaration.JobType == JobType.Recurring;

    private static string StandingTone(JobOperationalSummary summary) => !summary.Definition.IsPresent || summary.Definition.IsDisabled ? "neutral"
        : summary.LatestExecution?.State == JobExecutionState.Failed ? "error"
        : summary.RunningExecutionCount > 0 ? "info" : IsRecurring(summary) ? "success" : "primary";

    private string StandingLabel(JobOperationalSummary summary) => !summary.Definition.IsPresent ? L["Catalog:AbsentDefinition"]
        : summary.Definition.IsDisabled ? L["Catalog:Policy:Paused"]
        : summary.LatestExecution?.State == JobExecutionState.Failed ? L["Workspace:LatestFailed"]
        : summary.RunningExecutionCount > 0 ? L["ExecutionStates:Running"] : GetLifecycleLabel(summary);

    private string GetDetailHref(JobOperationalSummary summary) =>
        JobSchedulerUiUrls.JobDefinition(summary.Definition.Id, Navigation);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        // Close the native inspector promptly, then drain every admitted native/interop caller.
        var dialogRetirement = _dialogs?.DisposeAsync() ?? ValueTask.CompletedTask;
        return _operations.RetireAsync(() => dialogRetirement);
    }
}
