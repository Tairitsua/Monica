using Monica.UI.Hosting;
using Microsoft.Extensions.Localization;
using Monica.Core.Results;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Shared;
using Monica.JobScheduler.UI.Support;
using Monica.Modules;
using Monica.UI.Authorization;

namespace Monica.JobScheduler.UI.State;

internal sealed class JobCatalogPageStateFactory(
    JobSchedulerFacade facade,
    PermissionViewState access,
    TimeProvider clock,
    IStringLocalizer<JobSchedulerResource> localizer,
    SchedulerTimePresentation timePresentation)
{
    internal JobCatalogPageState Create(int pageSize) => new(facade, access, clock, localizer, timePresentation, pageSize);
}

/// <summary>
/// Owns one catalog page's bounded operational query, selection, mutations, and asynchronous lifetime.
/// </summary>
internal sealed class JobCatalogPageState : IAsyncDisposable
{
    private readonly JobSchedulerFacade _facade;
    private readonly PermissionViewState _access;
    private readonly TimeProvider _clock;
    private readonly IStringLocalizer<JobSchedulerResource> _localizer;
    private readonly SchedulerTimePresentation _timePresentation;
    private readonly OperationLifetime _lifetime = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly HashSet<JobId> _selectedJobIds = [];
    private int _loadVersion;

    internal JobCatalogPageState(
        JobSchedulerFacade facade,
        PermissionViewState access,
        TimeProvider clock,
        IStringLocalizer<JobSchedulerResource> localizer,
        SchedulerTimePresentation timePresentation,
        int pageSize)
    {
        _facade = facade;
        _access = access;
        _clock = clock;
        _localizer = localizer;
        _timePresentation = timePresentation;
        PageSize = Math.Clamp(pageSize, 1, 200);
        PageSizeOptions = [.. new[] { 10, 20, 50, 100, PageSize }.Distinct().Order()];
    }

    internal event Func<Task>? Changed;

    internal IReadOnlyList<JobOperationalSummary> Summaries { get; private set; } = [];
    internal IReadOnlyList<JobOperationalSummary> Catalog { get; private set; } = [];
    internal IReadOnlyDictionary<JobId, SchedulerJobEvidence> Evidence { get; private set; } = new Dictionary<JobId, SchedulerJobEvidence>();
    internal string? Standing { get; set; }
    internal string? Cadence { get; set; }
    internal string CatalogSort { get; set; } = "attention";
    internal bool IsCatalogTruncated { get; private set; }
    internal string? Slot { get; set; }
    private Dictionary<JobId, string> _cadences = [];
    internal string CadenceOf(JobOperationalSummary row) => _cadences[row.Definition.Id];

    internal IReadOnlyDictionary<string, int> StandingCounts
    {
        get
        {
            var counts = new Dictionary<string, int>();
            var query = CurrentQuery();
            foreach (var row in Catalog.Where(row => Matches(row, query, null, Cadence, Slot)))
            {
                var standing = StandingOf(row);
                counts[standing] = counts.GetValueOrDefault(standing) + 1;
                counts["all"] = counts.GetValueOrDefault("all") + 1;
            }
            return counts;
        }
    }

    internal IReadOnlyList<JobOperationalSummary> CompositionFor(string? map)
    {
        if (map == "matrix") return Catalog;
        var query = CurrentQuery();
        var rhythm = map == "rhythm";
        return Catalog.Where(row => Matches(row, query, Standing, rhythm ? null : Cadence, rhythm ? Slot : null)).ToArray();
    }

    internal string StandingOf(JobOperationalSummary row) => !row.Definition.IsPresent ? "absent"
        : row.Definition.IsDisabled || JobSchedulerUiPresentation.IsManualSuppressed(row) ? "paused"
        : Evidence.GetValueOrDefault(row.Definition.Id)?.NeedsAttention == true || row.LatestExecution?.State == JobExecutionState.Failed ? "attention"
        : Evidence.GetValueOrDefault(row.Definition.Id)?.IsAssessed != true ? "unknown"
        : row.Definition.Declaration.JobType == JobType.Triggered ? "ondemand" : "healthy";

    internal string StandingToneOf(JobOperationalSummary row) => StandingOf(row) switch
    {
        "paused" => "paused",
        "attention" when row.LatestExecution?.State == JobExecutionState.Failed => "error",
        _ => Evidence.GetValueOrDefault(row.Definition.Id)?.Tone ?? "neutral"
    };

    internal IEnumerable<(string Text, string Tone, string InstanceId)> Findings(JobOperationalSummary row)
    {
        if (StandingOf(row) != "attention" || !Evidence.TryGetValue(row.Definition.Id, out var evidence)) yield break;
        if (evidence.FailureStreak > 0)
        {
            var failure = evidence.Records.First(record => record.State == JobExecutionState.Failed);
            yield return (_localizer[evidence.FailureStreakIsLowerBound ? "Architecture:AtLeastStreak" : "Workspace:FailureStreak",
                evidence.FailureStreak], "error", failure.InstanceId);
        }
        else if (row.LatestExecution is { State: JobExecutionState.Failed } latest)
            yield return (_localizer["Workspace:LatestFailed"], "error", latest.InstanceId);
        else if (evidence.IsIntermittent)
            yield return (_localizer["Workspace:Intermittent"], "error",
                evidence.Records.First(record => record.State == JobExecutionState.Failed).InstanceId);

        if (!evidence.IsOverrun || ObservedAtUtc is not { } observed) yield break;
        foreach (var record in evidence.Records.Where(record => evidence.OverrunExecutionIds.Contains(record.InstanceId)))
        {
            var elapsed = SchedulerTimePresentation.GetExecutionDuration(record, observed);
            yield return (_localizer["Workspace:RunningFor", _timePresentation.FormatDuration(elapsed)], "warning", record.InstanceId);
        }
    }

    private JobDefinitionQuery CurrentQuery() => new()
    {
        OwnerKey = OwnerId,
        IsPresent = PresentFilter,
        JobType = SelectedJobType,
        IsDisabled = SelectedDisabledState,
        SearchText = SearchText?.Trim(),
        PageNumber = PageNumber,
        PageSize = PageSize
    };

    private bool Matches(JobOperationalSummary row, JobDefinitionQuery query, string? standing, string? cadence, string? slot)
    {
        var definition = row.Definition;
        return (query.OwnerKey is null || definition.OwnerKey == query.OwnerKey)
            && (query.IsPresent is null || definition.IsPresent == query.IsPresent)
            && (query.JobType is null || definition.Declaration.JobType == query.JobType)
            && (query.IsDisabled is null || definition.IsDisabled == query.IsDisabled)
            && (standing is null or "all" || StandingOf(row) == standing)
            && (cadence is null || CadenceOf(row) == cadence)
            && (slot is null || JobCatalogCursor.Key(row) == slot)
            && (string.IsNullOrEmpty(query.SearchText)
                || definition.EffectiveConfiguration.JobName.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase)
                || definition.Declaration.JobKey.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase)
                || definition.OwnerKey.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase));
    }

    internal DateTimeOffset? ObservedAtUtc { get; private set; }
    internal IReadOnlyList<KeyValuePair<string, int>> OwnerFacets { get; private set; } = [];
    internal IReadOnlyDictionary<JobType, int> JobTypeCounts { get; private set; } =
        new Dictionary<JobType, int>();
    private HashSet<JobId> _editable = [];
    private bool CanEdit(JobOperationalSummary row) => _editable.Contains(row.Definition.Id);
    internal bool CanSelect(JobOperationalSummary row) => row.Definition.IsPresent && CanEdit(row);
    internal IReadOnlySet<JobId> SelectedJobIds => _selectedJobIds;
    internal IReadOnlyList<JobOperationalSummary> SelectedRecurringSummaries => Summaries
        .Where(summary => summary.Definition.Declaration.JobType == JobType.Recurring
                          && _selectedJobIds.Contains(summary.Definition.Id))
        .ToArray();

    internal readonly record struct CatalogSelection(
        IReadOnlyList<JobOperationalSummary> Page, IReadOnlyList<JobOperationalSummary> Jobs);

    internal CatalogSelection CaptureSelection() => new(Summaries, SelectedRecurringSummaries);

    internal bool IsCurrent(CatalogSelection selection) =>
        IsAuthorized && !IsDisposed && !IsLoading && !IsMutating && ReferenceEquals(selection.Page, Summaries)
        && selection.Jobs.Count == _selectedJobIds.Count
        && selection.Jobs.All(row => _selectedJobIds.Contains(row.Definition.Id));

    internal string? SearchText { get; set; }
    internal string? OwnerId { get; set; }

    /// <summary>Gets or sets the selected job type. Ordinary entry includes recurring and triggered definitions.</summary>
    internal JobType? SelectedJobType { get; set; }
    internal bool? SelectedDisabledState { get; set; }

    /// <summary>
    /// Gets the optional presence scope applied to every catalog query. Ordinary entry includes both published
    /// and retained unpublished definitions; explicit true or false selects one population.
    /// </summary>
    internal bool? PresentFilter { get; private set; }

    internal bool AccessChecked { get; private set; }
    internal bool IsAuthorized { get; private set; }
    internal bool IsLoading { get; private set; }
    internal bool IsMutating { get; private set; }
    internal string? Error { get; private set; }

    /// <summary>Gets whether owner and type facets have a successful bounded source snapshot.</summary>
    internal bool HasLoadedFacets { get; private set; }

    /// <summary>Gets a facet-specific load failure, retaining any earlier accepted facet evidence.</summary>
    internal string? FacetsError { get; private set; }
    internal int PageNumber { get; private set; } = 1;
    internal int PageSize { get; private set; }
    internal int[] PageSizeOptions { get; }
    internal int TotalCount { get; private set; }
    internal bool HasSelection => _selectedJobIds.Count > 0;
    internal bool HasManualOnlySuppressedSelection =>
        SelectedRecurringSummaries.Any(JobSchedulerUiPresentation.IsManualOnlySuppressed);
    internal bool IsDisposed => _lifetime.IsRetired;

    internal Task RefreshCompositionAsync() => _lifetime.RunAsync(async token =>
    {
        if ((await EnsureAuthorizedAsync(token)).IsAuthorized) await LoadFacetsAsync(token);
        await NotifyChangedAsync();
    });

    /// <summary>
    /// Applies the page's exact deep-link filters before the first load. Omitted values include every retained
    /// definition and job type. Explicit presence and owner filters narrow that population.
    /// </summary>
    internal void ApplyInitialQuery(bool? present, string? owner)
    {
        PresentFilter = present;
        if (present is { } value)
        {
            PresentFilter = value;
            SelectedJobType = null;
        }

        if (!string.IsNullOrWhiteSpace(owner))
        {
            OwnerId = owner;
        }
    }

    internal Task InitializeAsync() => _lifetime.RunAsync(InitializeCoreAsync);

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            if (!_lifetime.TryApply(() => IsLoading = true)) return;
            await NotifyChangedAsync();
            if (!(await EnsureAuthorizedAsync(cancellationToken)).IsAuthorized) return;

            await LoadFacetsAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _lifetime.TryApply(() =>
            {
                if (!AccessChecked)
                {
                    ClearResults();
                    AccessChecked = true;
                    IsAuthorized = false;
                }
                FacetsError = exception.Message;
                Error = exception.Message;
            });
        }
        finally
        {
            try
            {
                if (_lifetime.TryApply(() => IsLoading = false)) await NotifyChangedAsync();
            }
            finally { _loadGate.Release(); }
        }
    }

    internal void Search()
    {
        _selectedJobIds.Clear();
    }

    internal void Reset()
    {
        SearchText = null;
        OwnerId = null;
        SelectedJobType = null;
        SelectedDisabledState = null;
        _selectedJobIds.Clear();
    }

    /// <summary>Selects one job type, or all types when <paramref name="jobType"/> is null.</summary>
    internal void SelectJobType(JobType? jobType)
    {
        if (SelectedJobType == jobType)
        {
            return;
        }

        SelectedJobType = jobType;
        _selectedJobIds.Clear();
    }

    internal void SelectDisabledState(bool? disabled)
    {
        if (SelectedDisabledState == disabled)
        {
            return;
        }

        SelectedDisabledState = disabled;
        _selectedJobIds.Clear();
    }

    /// <summary>Loads the exact table request captured at admission; each caller receives its own page.</summary>
    internal Task<QueryResult<JobOperationalSummary>> LoadTableAsync(
        SchedulerPage page,
        CancellationToken requestCancellation)
    {
        JobDefinitionQuery? query = null;
        var version = 0;
        _lifetime.TryApply(() =>
        {
            PageNumber = Math.Max(1, page.Number);
            PageSize = Math.Clamp(page.Size, 1, 200);
            version = ++_loadVersion;
            query = CurrentQuery();
        });
        var slot = Slot;
        var standing = Standing;
        var cadence = Cadence;
        var sort = CatalogSort;
        return _lifetime.RunAsync(async token =>
        {
            var result = await LoadAsync(query!, standing, cadence, slot, sort, version, token);
            token.ThrowIfCancellationRequested();
            return result;
        }, requestCancellation);
    }

    internal void ToggleSelection(JobOperationalSummary summary)
    {
        if (!CanEdit(summary))
        {
            return;
        }

        var jobId = summary.Definition.Id;
        if (!_selectedJobIds.Add(jobId))
        {
            _selectedJobIds.Remove(jobId);
        }
    }

    internal void SelectAllRecurring(bool selected)
    {
        _selectedJobIds.Clear();
        if (selected)
        {
            foreach (var summary in Summaries.Where(CanSelect))
            {
                _selectedJobIds.Add(summary.Definition.Id);
            }
        }
    }

    internal void ApplyPolicy(JobId jobId, JobPolicy policy)
    {
        var items = Summaries.ToArray();
        var index = Array.FindIndex(items, summary =>
            summary.Definition.Id == jobId);
        if (index < 0)
        {
            return;
        }

        var updatedDefinition = items[index].Definition with { Policy = policy };
        Evidence = Evidence.ToDictionary(pair => pair.Key, pair => pair.Key == jobId ? pair.Value with { Definition = updatedDefinition } : pair.Value);
        var isRecurring = updatedDefinition.Declaration.JobType == JobType.Recurring;
        var suspensionReasons = isRecurring
            ? JobSchedulerUiPresentation.SetOperatorPolicySuspension(
                items[index].SuspensionReasons,
                updatedDefinition.IsDisabled)
            : JobRecurringScheduleSuspensionReason.None;
        items[index] = items[index] with
        {
            Definition = updatedDefinition,
            RecurringScheduleStatus = isRecurring
                ? suspensionReasons != JobRecurringScheduleSuspensionReason.None
                    ? JobRecurringScheduleStatus.Suspended
                    : JobRecurringScheduleStatus.AwaitingSynchronization
                : JobRecurringScheduleStatus.NotRecurring,
            SuspensionReasons = suspensionReasons,
            NextOccurrenceUtc = isRecurring ? null : items[index].NextOccurrenceUtc
        };
        Catalog = Catalog.Select(row => row.Definition.Id == jobId ? items[index] : row).ToArray();
        Summaries = items;
    }

    internal Task<Result<JobPolicy>> SetDisabledAsync(JobOperationalSummary summary, bool disabled) =>
        _lifetime.RunAsync(token => SetDisabledCoreAsync(summary, disabled, token));

    private async Task<Result<JobPolicy>> SetDisabledCoreAsync(
        JobOperationalSummary summary, bool disabled, CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_lifetime.TryApply(() => IsMutating = true)) throw new OperationCanceledException(cancellationToken);
            await NotifyChangedAsync();
            var access = await EnsureAuthorizedAsync(cancellationToken);
            if (!access.IsAuthorized)
                return Result.Failure<JobPolicy>(access.Error ?? _localizer["Access:DeniedDescription"].Value);
            if (disabled && JobSchedulerUiPresentation.IsManualOnlySuppressed(summary))
                return Result.Failure<JobPolicy>(_localizer["Catalog:Messages:PauseUnavailableManual"]);

            var definition = summary.Definition;
            var result = await _facade.UpdatePolicyAsync(
                definition.OwnerKey,
                definition.Declaration.JobKey,
                new JobPolicyChange
                {
                    Overrides = definition.Policy.Overrides with { DisabledOverride = disabled },
                    ExpectedConcurrencyStamp = definition.Policy.ConcurrencyStamp
                }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.IsSuccess())
            {
                var policy = result.Data ?? throw new InvalidOperationException("The policy update returned no data.");
                _lifetime.TryApply(() => ApplyPolicy(definition.Id, policy));
            }
            return result;
        }
        finally
        {
            try
            {
                if (_lifetime.TryApply(() => IsMutating = false)) await NotifyChangedAsync();
            }
            finally { _mutationGate.Release(); }
        }
    }

    internal Task<Result<JobExecutionSummary>> RunRecurringNowAsync(JobOperationalSummary summary) =>
        _lifetime.RunAsync(token => RunRecurringNowCoreAsync(summary, token));

    private async Task<Result<JobExecutionSummary>> RunRecurringNowCoreAsync(
        JobOperationalSummary summary, CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_lifetime.TryApply(() => IsMutating = true)) throw new OperationCanceledException(cancellationToken);
            await NotifyChangedAsync();
            var access = await EnsureAuthorizedAsync(cancellationToken);
            if (!access.IsAuthorized)
                return Result.Failure<JobExecutionSummary>(access.Error ?? _localizer["Access:DeniedDescription"].Value);
            var definition = summary.Definition;
            var result = await _facade.RunRecurringNowAsync(new JobRecurringRunNowRequest
            {
                OwnerKey = definition.OwnerKey,
                JobKey = definition.Declaration.JobKey
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            try
            {
                if (_lifetime.TryApply(() => IsMutating = false)) await NotifyChangedAsync();
            }
            finally { _mutationGate.Release(); }
        }
    }

    internal Task<Result<JobPolicyBatchUpdateResult>> SetSelectedDisabledAsync(bool disabled) =>
        SetSelectedDisabledAsync(disabled, SelectedRecurringSummaries);

    /// <summary>Mutates only the exact identities and policy revisions accepted by the confirmation dialog.</summary>
    /// <remarks>Selection changes after confirmation or during authorization cannot retarget the admitted batch.</remarks>
    internal Task<Result<JobPolicyBatchUpdateResult>> SetSelectedDisabledAsync(
        bool disabled, IReadOnlyList<JobOperationalSummary> confirmedSelection)
    {
        ArgumentNullException.ThrowIfNull(confirmedSelection);
        var selected = confirmedSelection.ToArray();
        return _lifetime.RunAsync(token => SetSelectedDisabledCoreAsync(disabled, selected, token));
    }

    private async Task<Result<JobPolicyBatchUpdateResult>> SetSelectedDisabledCoreAsync(
        bool disabled, IReadOnlyList<JobOperationalSummary> selected, CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_lifetime.TryApply(() => IsMutating = true)) throw new OperationCanceledException(cancellationToken);
            await NotifyChangedAsync();
            var access = await EnsureAuthorizedAsync(cancellationToken);
            if (!access.IsAuthorized)
                return Result.Failure<JobPolicyBatchUpdateResult>(access.Error ?? _localizer["Access:DeniedDescription"].Value);
            if (selected.Count == 0) return Result.Failure<JobPolicyBatchUpdateResult>(_localizer["Catalog:Batch:Empty"].Value);
            if (selected.Any(static summary => summary.Definition.Declaration.JobType != JobType.Recurring))
                throw new ArgumentException("A catalog policy batch accepts only confirmed recurring definitions.", nameof(selected));
            if (disabled && selected.Any(JobSchedulerUiPresentation.IsManualOnlySuppressed))
                return Result.Failure<JobPolicyBatchUpdateResult>(_localizer["Catalog:Batch:PauseUnavailableManual"].Value);

            var result = await _facade.UpdatePoliciesAsync(new JobPolicyBatchUpdateRequest
            {
                Items = selected.Select(summary => new JobPolicyBatchUpdateItem
                {
                    OwnerKey = summary.Definition.OwnerKey,
                    JobKey = summary.Definition.Declaration.JobKey,
                    Overrides = summary.Definition.Policy.Overrides with { DisabledOverride = disabled },
                    ExpectedConcurrencyStamp = summary.Definition.Policy.ConcurrencyStamp
                }).ToArray()
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.IsSuccess())
            {
                var batch = result.Data ?? throw new InvalidOperationException("The policy batch update returned no data.");
                _lifetime.TryApply(() =>
                {
                    foreach (var item in batch.Items.Where(static item => item.IsSucceeded))
                    {
                        var jobId = new JobId(item.OwnerKey, item.JobKey);
                        ApplyPolicy(jobId, item.Policy!);
                        _selectedJobIds.Remove(jobId);
                    }
                });
            }
            return result;
        }
        finally
        {
            try
            {
                if (_lifetime.TryApply(() => IsMutating = false)) await NotifyChangedAsync();
            }
            finally { _mutationGate.Release(); }
        }
    }

    internal Task<bool> ReauthorizeAsync() => _lifetime.RunAsync(async token =>
        (await EnsureAuthorizedAsync(token)).IsAuthorized);

    public ValueTask DisposeAsync()
    {
        Changed = null;
        return _lifetime.RetireAsync(() =>
        {
            _loadGate.Dispose();
            _mutationGate.Dispose();
        });
    }

    private async Task<QueryResult<JobOperationalSummary>> LoadAsync(
        JobDefinitionQuery query, string? standing, string? cadence, string? slot, string sort, int version, CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_lifetime.TryApply(() => IsLoading = true)) throw new OperationCanceledException(cancellationToken);
            await NotifyChangedAsync();
            if (!(await EnsureAuthorizedAsync(cancellationToken)).IsAuthorized)
            {
                return new([], 0);
            }
            await LoadFacetsAsync(cancellationToken);
            if (FacetsError is not null) throw new InvalidOperationException(FacetsError);
            var candidates = Catalog.Where(row => Matches(row, query, standing, cadence, slot));
            var ordered = sort switch
            {
                "name" => candidates.OrderBy(row => row.Definition.EffectiveConfiguration.JobName, StringComparer.CurrentCulture),
                "owner" => candidates.OrderBy(row => row.Definition.OwnerKey, StringComparer.Ordinal)
                    .ThenBy(row => row.Definition.EffectiveConfiguration.JobName, StringComparer.CurrentCulture),
                _ => (sort switch
                {
                    "capacity" => candidates.OrderByDescending(row => row.Definition.LastSkippedAtUtc),
                    "next" => candidates.OrderBy(row => row.NextOccurrenceUtc ?? DateTimeOffset.MaxValue),
                    _ => candidates.OrderBy(_ => 0)
                }).ThenBy(row => StandingOf(row) switch
                {
                    "attention" => 0, "unknown" => 1, "healthy" => 2, "ondemand" => 3, "paused" => 4, _ => 5
                }).ThenByDescending(row => Evidence[row.Definition.Id].FailureStreak)
                  .ThenBy(row => row.Definition.EffectiveConfiguration.JobName, StringComparer.CurrentCulture)
            };
            var matches = ordered.ThenBy(row => row.Definition.OwnerKey, StringComparer.Ordinal)
                .ThenBy(row => row.Definition.Declaration.JobKey, StringComparer.Ordinal).ToArray();
            var offset = (long)(query.PageNumber - 1) * query.PageSize;
            var page = new QueryResult<JobOperationalSummary>(
                offset >= matches.Length ? [] : matches.Skip((int)offset).Take(query.PageSize).ToList(),
                matches.Length);
            var editable = new HashSet<JobId>();
            foreach (var row in page.Items)
            {
                var definition = row.Definition;
                if (definition.Declaration.JobType == JobType.Recurring &&
                    (await _access.EvaluateAsync(JobSchedulerPermissions.UpdatePolicy, definition.Resource(), cancellationToken)).IsAllowed)
                    editable.Add(definition.Id);
            }
            cancellationToken.ThrowIfCancellationRequested();
            _lifetime.TryApply(() =>
            {
                if (version != _loadVersion) return;
                _editable = editable;
                Summaries = page.Items;
                TotalCount = page.TotalCount;
                Error = null;
                RetainVisibleSelection();
            });
            return page;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _lifetime.TryApply(() =>
            {
                if (version != _loadVersion) return;
                Summaries = [];
                TotalCount = 0;
                _selectedJobIds.Clear();
                Error = exception.Message;
            });
            return new([], 0);
        }
        finally
        {
            try
            {
                if (_lifetime.TryApply(() => IsLoading = false)) await NotifyChangedAsync();
            }
            finally { _loadGate.Release(); }
        }
    }

    private async Task LoadFacetsAsync(CancellationToken cancellationToken)
    {
        var catalog = new List<JobOperationalSummary>();
        var total = 0;
        for (var pageNumber = 1; pageNumber <= 10; pageNumber++)
        {
            var response = await _facade.QueryOperationalSummariesAsync(new JobDefinitionQuery { PageNumber = pageNumber, PageSize = 200 }, cancellationToken);
            var catalogError = response.WithoutData();
            var page = response.Data;
            if (response.IsFailure() || page is null)
            {
                RejectFacets(catalogError, "The job catalog was unavailable.");
                return;
            }
            catalog.AddRange(page.Items); total = page.TotalCount;
            if (catalog.Count >= total || page.Items.Count == 0) break;
        }
        var observedAtUtc = _clock.GetUtcNow();
        var sampleResult = await SchedulerExecutionSample.LoadAsync(_facade, new JobExecutionQuery
        {
            SchedulerScopeKey = string.Empty,
            CreatedAfterUtc = observedAtUtc.AddHours(-1),
            CreatedBeforeUtc = observedAtUtc
        }, cancellationToken);
        if (sampleResult.AccessDenied())
        {
            RejectFacets(sampleResult.WithoutData(), _localizer["Access:DeniedDescription"]);
            return;
        }
        // Unavailable history alone does not invalidate independently accepted definitions or latest executions.
        var sample = sampleResult.Data;
        var records = (sample?.Records ?? []).Concat(catalog.Select(row => row.LatestExecution).OfType<JobExecutionSummary>()).DistinctBy(record => record.InstanceId).ToLookup(record => new JobId(record.Template.OwnerKey, record.Template.JobKey));
        var evidence = catalog.ToDictionary(row => row.Definition.Id, row => SchedulerJobEvidence.Create(row.Definition, records[row.Definition.Id], observedAtUtc, sample is { IsTruncated: false }));
        var cadences = catalog.ToDictionary(row => row.Definition.Id, row => SchedulerCadence.Bucket(row.Definition, observedAtUtc));
        var scopedDefinitions = catalog.Select(row => row.Definition)
            .Where(definition => PresentFilter is null || definition.IsPresent == PresentFilter)
            .ToArray();
        var ownerFacets = scopedDefinitions
            .GroupBy(static definition => definition.OwnerKey, StringComparer.Ordinal)
            .OrderBy(static group => group.Key, StringComparer.Ordinal)
            .Select(static group => KeyValuePair.Create(group.Key, group.Count()))
            .ToArray();
        var jobTypeCounts = scopedDefinitions
            .GroupBy(static definition => definition.Declaration.JobType)
            .ToDictionary(static group => group.Key, static group => group.Count());
        _lifetime.TryApply(() =>
        {
            OwnerFacets = ownerFacets;
            Catalog = catalog;
            _cadences = cadences;
            Evidence = evidence;
            IsCatalogTruncated = catalog.Count < total;
            ObservedAtUtc = observedAtUtc;
            JobTypeCounts = jobTypeCounts;
            HasLoadedFacets = true;
            FacetsError = null;
        });
    }

    private void RejectFacets(Result error, string fallback) => _lifetime.TryApply(() =>
    {
        if (error.AccessDenied())
        {
            ClearResults();
            IsAuthorized = false;
        }
        FacetsError = error.DisplayMessage(_localizer) ?? fallback;
    });

    private void ClearResults()
    {
        _editable.Clear();
        Summaries = [];
        TotalCount = 0;
        PageNumber = 1;
        Error = null;
        _selectedJobIds.Clear();
        OwnerFacets = [];
        Catalog = [];
        _cadences = [];
        Evidence = new Dictionary<JobId, SchedulerJobEvidence>();
        ObservedAtUtc = null;
        JobTypeCounts = new Dictionary<JobType, int>();
        HasLoadedFacets = false;
        FacetsError = null;
    }

    private void RetainVisibleSelection()
    {
        _selectedJobIds.IntersectWith(Summaries.Where(CanSelect).Select(row => row.Definition.Id));
    }

    private async Task<(bool IsAuthorized, string? Error)> EnsureAuthorizedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var authorized = (await _access.EvaluateAsync(JobSchedulerPermissions.View, ct: cancellationToken)).IsAllowed;
            cancellationToken.ThrowIfCancellationRequested();
            var accepted = _lifetime.TryApply(() =>
            {
                IsAuthorized = authorized;
                AccessChecked = true;
                if (!authorized) ClearResults();
            });
            return (accepted && authorized, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var error = string.IsNullOrWhiteSpace(exception.Message)
                ? _localizer["Access:DeniedDescription"].Value : exception.Message;
            _lifetime.TryApply(() =>
            {
                ClearResults();
                IsAuthorized = false;
                AccessChecked = true;
                Error = error;
            });
            return (false, error);
        }
    }

    private async Task NotifyChangedAsync()
    {
        var handlers = _lifetime.SnapshotHandlers(Changed);
        foreach (var handler in handlers)
        {
            await handler();
        }
    }
}
