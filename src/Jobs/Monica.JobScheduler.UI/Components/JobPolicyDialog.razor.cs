using Monica.UI.Hosting;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using Monica.Core.Results;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Shared;
using Monica.JobScheduler.UI.UIJobScheduler.State;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Monica.Modules;
using Monica.UI.Authorization;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.Components;

/// <summary>Hosts a focused schedule or execution/retention policy editor for one exact definition.</summary>
/// <remarks>
/// The first parameters become the optimistic baseline. A save freezes its exact job identity and complete
/// replacement change before authorization. A conflicting save independently authorizes its reload and rebases
/// untouched fields while preserving drafts. Retirement cancels and drains every admitted backend operation;
/// repeated disposal observes the same completion before the draft is released.
/// </remarks>
public partial class JobPolicyDialog : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime = new();
    private JobPolicyEditorState? _state;
    private bool _isSaving;
    private string? _error;
    private readonly string _editorId = $"policy-{Guid.NewGuid():N}";
    private PolicyNumberDraft[] _numbers = [];
    private ElementReference _form;
    private ElementReference _actions;
    private DotNetObjectReference<JobPolicyDialog>? _receiver;
    private long _edit;
    private long _receipt;
    private bool _committed;
    private bool _reloadRequired;

    [Inject] private IJSRuntime JS { get; set; } = null!;
    [CascadingParameter] private MoDialogSession Dialog { get; set; } = null!;
    [Inject] private JobSchedulerFacade Facade { get; set; } = null!;
    [Inject] private PermissionViewState Access { get; set; } = null!;
    [Inject] private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;
    [Inject] private TimeProvider TimeProvider { get; set; } = null!;
    [Inject] private SchedulerTimePresentation TimePresentation { get; set; } = null!;

    /// <summary>Gets or sets the exact definition used as the initial immutable optimistic policy baseline.</summary>
    /// <remarks>Changing parameters does not retarget an open editor; open a new native dialog for another job.</remarks>
    [Parameter, EditorRequired] public JobDefinition Definition { get; set; } = null!;

    /// <summary>Gets or sets the optional accepted operational projection used to compare the stored schedule cursor.</summary>
    [Parameter] public JobOperationalSummary? OperationalSummary { get; set; }

    /// <summary>Gets or sets when the caller accepted the projection; omission uses the injected clock on initialization.</summary>
    [Parameter] public DateTimeOffset? ObservedAtUtc { get; set; }

    /// <summary>Gets whether this editor presents only the recurring schedule while preserving every other policy override.</summary>
    [Parameter] public bool ScheduleOnly { get; set; }

    private bool IsDisposed => _lifetime.IsRetired;

    private string DescribePreservedDrafts(JobPolicyEditorState state) =>
        L["Policy:Conflict:DraftsPreserved",
            state.ConflictPreviousPolicyRevision ?? L["Common:NotAvailable"].Value,
            state.Definition.Policy.ConcurrencyStamp];

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        if (!Dialog.TryRegisterRetirement(() => RetireAsync().AsTask())) return;
        _state = JobPolicyEditorState.Create(Definition, OperationalSummary, ObservedAtUtc ?? TimeProvider.GetUtcNow());
        if (!ScheduleOnly)
            _numbers = [.. Enum.GetValues<PolicyNumber>().Select(field => new PolicyNumberDraft(field, _state))];
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || IsDisposed || _state is null) return;
        try
        {
            await _lifetime.RunAsync(async token =>
            {
                await using var module = await JS.InvokeAsync<IJSObjectReference>("import", token,
                    "./_content/Monica.JobScheduler.UI/Components/JobPolicyDialog.razor.js");
                token.ThrowIfCancellationRequested();
                _receiver = DotNetObjectReference.Create(this);
                await module.InvokeVoidAsync("attach", token, _form, _actions, _receiver);
            });
        }
        catch (OperationCanceledException) when (IsDisposed) { }
        catch (JSDisconnectedException) { }
    }

    /// <summary>Acknowledges the latest browser edit sequence for this live editor. Does not authorize a save.</summary>
    [JSInvokable]
    public void AcknowledgeEdit(string editorId, long revision)
    {
        if (editorId != _editorId || revision <= _edit || IsDisposed || _isSaving || _committed) return;
        _edit = revision;
        StateHasChanged();
    }

    /// <summary>Accepts a single form submission for the acknowledged draft, rejecting stale and duplicate deliveries.</summary>
    /// <remarks>The sequence belongs to this dialog only. Persistence remains subject to authorization and optimistic concurrency.</remarks>
    [JSInvokable]
    public async Task SubmitAsync(string editorId, long requestId, long revision, Dictionary<string, string>? fields, string mode)
    {
        if (IsDisposed || _isSaving || _committed || editorId != _editorId || requestId != _receipt + 1) return;
        if (revision == _edit && MatchesDraft(fields, mode))
        {
            var save = SaveAsync();
            if (!save.IsCompleted) StateHasChanged();
            await save;
        }
        else
        {
            _error = L["Policy:Unsynced"];
        }
        if (IsDisposed || _committed) return;
        // Every failure, including an identical repeated error, has a distinct receipt.
        _receipt = requestId;
        StateHasChanged();
    }

    private bool MatchesDraft(IReadOnlyDictionary<string, string>? fields, string mode)
    {
        if (_state is null || fields is null) return false;
        if (!ScheduleOnly)
        {
            return mode == (_state.DisabledOverride switch { true => "disabled", false => "enabled", null => "inherit" })
                && MatchesExactFields(fields, _numbers.Select(row => new KeyValuePair<string, string>(row.Field.ToString(), row.Text)));
        }

        return _state.Schedule is { } schedule && MatchesExactFields(fields, ScheduleFields(schedule));
    }

    private static bool MatchesExactFields(
        IReadOnlyDictionary<string, string> actual,
        IEnumerable<KeyValuePair<string, string>> expected)
    {
        var expectedCount = 0;
        foreach (var (key, value) in expected)
        {
            expectedCount++;
            if (!actual.TryGetValue(key, out var observed) || !string.Equals(observed, value, StringComparison.Ordinal))
                return false;
        }

        return actual.Count == expectedCount;
    }

    private static IEnumerable<KeyValuePair<string, string>> ScheduleFields(CronPolicyDraft schedule)
    {
        yield return new("expression", schedule.EffectiveExpression);
        foreach (var (prefix, boundary) in new[] { ("start", schedule.StartBoundary), ("end", schedule.EndBoundary) })
        {
            yield return new($"{prefix}:mode", boundary.Mode.ToString());
            if (boundary.Mode != CronBoundaryOverrideMode.Value) continue;
            yield return new($"{prefix}:date", boundary.LocalDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty);
            yield return new($"{prefix}:time", boundary.LocalTime?.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) ?? string.Empty);
        }
    }

    private async Task SaveAsync()
    {
        PolicySaveRequest? request = null;
        _lifetime.TryApply(() =>
        {
            if (_isSaving || _state is not { } state || !CanSaveDraft) return;
            request = new(state, state.Definition.Id,
                ScheduleOnly ? state.CreateChange() : state.CreateOperationalPolicyChange());
            _isSaving = true;
            _error = null;
        });
        if (request is null) return;

        try { await _lifetime.RunAsync(token => SaveOwnedAsync(request, token)); }
        catch (OperationCanceledException) when (IsDisposed) { }
        finally { _lifetime.TryApply(() => _isSaving = false); }
    }

    private async Task SaveOwnedAsync(PolicySaveRequest request, CancellationToken cancellationToken)
    {
        try { await SaveCoreAsync(request, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            ApplyError(request, L["Catalog:Messages:UpdateFailed"]);
        }
    }

    private async Task SaveCoreAsync(PolicySaveRequest request, CancellationToken cancellationToken)
    {
        if (!(await Access.EvaluateAsync(JobSchedulerPermissions.View, ct: cancellationToken)).IsAllowed)
        {
            ApplyError(request, L["Access:DeniedDescription"]);
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var result = await Facade.UpdatePolicyAsync(request.JobId.OwnerKey, request.JobId.JobKey,
            request.Change, cancellationToken);
        if (IsDisposed || !ReferenceEquals(_state, request.State)) return;

        var error = result.WithoutData();
        var policy = result.Data;
        if (result.IsFailure())
        {
            if (result.Status is ResultStatus.Conflict or ResultStatus.InternalError)
                await ReconcileAsync(request, result.Status == ResultStatus.InternalError, cancellationToken);
            else ApplyError(request, error.DisplayMessage(L));
            return;
        }
        Accept(request, policy!);
    }

    private void Accept(PolicySaveRequest request, JobPolicy policy)
    {
        if (!_lifetime.TryApply(() =>
            {
                request.State.ClearConflict();
                _committed = true;
            })) return;
        if (!IsDisposed) Dialog.Accept(policy);
    }

    private async Task ReconcileAsync(PolicySaveRequest request, bool uncertain, CancellationToken cancellationToken)
    {
        if (!(await Access.EvaluateAsync(JobSchedulerPermissions.View, ct: cancellationToken)).IsAllowed)
        {
            if (uncertain) _lifetime.TryApply(() => _reloadRequired = true);
            ApplyError(request, L["Access:DeniedDescription"]);
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        // A storage exception can occur after a commit. Read the exact target before permitting another write.
        var latestResult = await Facade.GetOperationalSummaryAsync(request.JobId, cancellationToken);
        if (IsDisposed || !ReferenceEquals(_state, request.State)) return;
        var latest = latestResult.Data;
        if (latestResult.IsFailure() || latest is null)
        {
            _lifetime.TryApply(() =>
            {
                _reloadRequired = true;
                _error = L[uncertain ? "Policy:Unconfirmed" : "Policy:Conflict:ReloadFailed"];
            });
            return;
        }
        if (uncertain)
        {
            var policy = latest.Definition.Policy;
            if (policy.ConcurrencyStamp == request.Change.ExpectedConcurrencyStamp)
            {
                ApplyError(request, L["Catalog:Messages:UpdateFailed"]);
                return;
            }
            if (policy.Overrides == request.Change.Overrides)
            {
                Accept(request, policy);
                return;
            }
        }
        var observedAt = TimeProvider.GetUtcNow();
        _lifetime.TryApply(() =>
        {
            request.State.RebaseAfterConflict(latest.Definition, latest, observedAt, operationalPolicyOnly: !ScheduleOnly);
            foreach (var row in _numbers) row.Rebase(request.State);
            _error = null;
        });
    }

    private void ApplyError(PolicySaveRequest request, string? error) => _lifetime.TryApply(() =>
    {
        if (ReferenceEquals(_state, request.State)) _error = error;
    });

    private void UpdateDraft(Action<JobPolicyEditorState> update) => _lifetime.TryApply(() =>
    {
        if (_isSaving || _state is not { } state) return;
        update(state);
        if (!_reloadRequired) _error = null;
    });

    private void SetDisabledOverride(bool? value) => UpdateDraft(state => state.DisabledOverride = value);
    private void EditNumber(PolicyNumberDraft row, string? text) =>
        UpdateDraft(state => row.Edit(state, text ?? string.Empty));

    private void DraftChanged() => UpdateDraft(static _ => { });
    private void DiscardScheduleDraft() => UpdateDraft(static state => state.DiscardScheduleDraft());

    private string NumberError(PolicyNumberDraft row, string label) => row.Error switch
    {
        PolicyInputError.Number => L["Policy:Validation:Number"],
        PolicyInputError.WholeNumber => L["Policy:Validation:WholeNumber"],
        PolicyInputError.Minimum => L["Policy:Validation:NumericMinimum", label, row.Minimum],
        PolicyInputError.Timeout => L["Policy:Validation:Timeout"],
        _ => string.Empty
    };

    private string Declared(PolicyNumber field) => field switch
    {
        PolicyNumber.MaxConcurrency => _state!.Definition.Declaration.MaxConcurrency.ToString(),
        PolicyNumber.RetryCount => _state!.Definition.Declaration.RetryCount.ToString(),
        PolicyNumber.ExecutionTimeout => FormatDuration(_state!.Definition.Declaration.MaxExecutionTimeout),
        PolicyNumber.MaxRecords => JobPolicy.DEFAULT_MAX_RETAINED_HISTORY_RECORDS.ToString(),
        PolicyNumber.MaxDays => L["Policy:Values:NoLimit"],
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private string Effective(PolicyNumberDraft row) => !row.IsValid ? L["Common:NotAvailable"].Value : row.Field switch
    {
        PolicyNumber.MaxConcurrency => _state!.EffectiveMaxConcurrency.ToString(),
        PolicyNumber.RetryCount => _state!.EffectiveRetryCount.ToString(),
        PolicyNumber.ExecutionTimeout => FormatDuration(_state!.EffectiveTimeout),
        PolicyNumber.MaxRecords => _state!.EffectiveMaxRetainedHistoryRecords == 0
            ? L["Policy:Values:NoLimit"] : _state.EffectiveMaxRetainedHistoryRecords.ToString(),
        PolicyNumber.MaxDays => _state!.EffectiveMaxRetentionDays is { } days
            ? L["Policy:Values:Days", days] : L["Policy:Values:NoLimit"],
        _ => throw new ArgumentOutOfRangeException(nameof(row))
    };

    private int PolicyChangeCount => _state?.OperationalPolicyChangeCount ?? 0;

    private bool CanSaveDraft => !_reloadRequired && !_committed && _state is { } state
        && (ScheduleOnly ? state.CanSave : state.CanSaveOperationalPolicy && _numbers.All(row => row.IsValid));

    private string EnabledLabel(bool enabled) => enabled ? L["Policy:Values:Enabled"] : L["Policy:Values:Disabled"];
    private string FormatDuration(TimeSpan value) => TimePresentation.FormatDuration(value);
    private void Cancel() { if (!IsDisposed && !_isSaving) Dialog.Cancel(); }

    /// <summary>Cancels and drains the admitted save, then releases its draft; concurrent calls share actual completion.</summary>
    public ValueTask DisposeAsync() => RetireAsync();

    private ValueTask RetireAsync() => _lifetime.RetireAsync(() =>
    {
        _receiver?.Dispose();
        _state = null;
    });

    private sealed record PolicySaveRequest(JobPolicyEditorState State, JobId JobId, JobPolicyChange Change);
}
