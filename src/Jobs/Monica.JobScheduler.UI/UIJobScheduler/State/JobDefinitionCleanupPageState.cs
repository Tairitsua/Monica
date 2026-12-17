using Monica.UI.Hosting;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Monica.Core.Results;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Shared;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Monica.Modules;
using Monica.UI.Authorization;

namespace Monica.JobScheduler.UI.UIJobScheduler.State;

internal sealed class JobDefinitionCleanupPageStateFactory(JobSchedulerFacade facade, PermissionViewState access,
    IOptions<ModuleJobSchedulerOption> options, IStringLocalizer<JobSchedulerResource> localizer)
{
    internal JobDefinitionCleanupPageState Create() => new(facade, access, options.Value, localizer);
}

/// <summary>Owns bounded evidence, exact selection and serialized maintenance until the route drains.</summary>
internal sealed class JobDefinitionCleanupPageState(JobSchedulerFacade facade, PermissionViewState access,
    ModuleJobSchedulerOption options, IStringLocalizer<JobSchedulerResource> localizer) : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly HashSet<JobId> _selected = [];
    private int _queryVersion;
    private JobDefinitionCleanupQuery? _acceptedQuery;
    internal event Func<Task>? Changed;
    internal bool AccessChecked { get; private set; }
    internal bool IsAuthorized { get; private set; }
    private HashSet<JobId> _removable = [];
    internal bool CanRetireInspection { get; private set; }
    internal bool CanRemoveInspection { get; private set; }
    internal bool Autonomous => options.AutonomousWork;
    internal bool CanRemove(JobId id) => IsCurrent && _removable.Contains(id);
    private bool IsCurrent => Autonomous && IsAuthorized && !IsStale && Snapshot is not null;
    internal bool Busy { get; private set; }
    internal bool IsStale { get; private set; }
    internal bool CanWrite => IsCurrent && _removable.Count != 0;
    internal string? Error { get; private set; }
    internal string? OperationError { get; private set; }
    internal JobDefinitionCleanupSnapshot? Snapshot { get; private set; }
    internal JobDefinitionCleanupItem? Inspection { get; private set; }
    internal IReadOnlySet<JobId> Selected => _selected;
    internal JobDefinitionMaintenanceResult? Receipt { get; private set; }
    internal bool ReceiptIsRetirement { get; private set; }

    internal readonly record struct CleanupSelection(JobDefinitionCleanupSnapshot? Inventory, JobId[] Targets);

    internal CleanupSelection CaptureSelection() => new(Snapshot, [.. _selected]);

    internal bool Shows(JobDefinitionCleanupSnapshot snapshot) =>
        !_lifetime.IsRetired && !Busy && ReferenceEquals(Snapshot, snapshot);

    internal bool Matches(CleanupSelection selection) =>
        selection.Inventory is { } snapshot && Shows(snapshot) && _selected.SetEquals(selection.Targets);

    internal void Toggle(JobId id, bool selected) => _lifetime.TryApply(() =>
    {
        if (!selected) _selected.Remove(id);
        else if (CanRemove(id) && _selected.Count < JobDefinitionCleanupRequest.MAX_DEFINITIONS) _selected.Add(id);
    });

    internal void SelectReadyPage() => _lifetime.TryApply(() =>
    {
        foreach (var item in Snapshot?.Items ?? [])
            if (CanRemove(item.Id) && item.State == JobDefinitionCleanupState.Ready && _selected.Count < JobDefinitionCleanupRequest.MAX_DEFINITIONS)
                _selected.Add(item.Id);
    });

    internal void ClearSelection() => _lifetime.TryApply(_selected.Clear);

    internal Task RefreshAsync(JobDefinitionCleanupQuery query)
    {
        var version = Interlocked.Increment(ref _queryVersion);
        return RunAsync(async token =>
        {
            _lifetime.TryApply(() =>
            {
                if (version == _queryVersion && query != _acceptedQuery) { Snapshot = null; Error = null; IsStale = true; }
            });
            if (!Autonomous || !await AuthorizeAsync(token)) return false;
            var response = await facade.QueryDefinitionCleanupAsync(query, token);
            var removable = new HashSet<JobId>();
            if (response.Data is { } snapshot)
            {
                foreach (var id in snapshot.Items.Select(item => item.Id).Concat(_selected).Distinct())
                    if (await AllowedAsync(JobSchedulerPermissions.RemoveDefinition, id, token)) removable.Add(id);
            }
            _lifetime.TryApply(() =>
            {
                if (version != _queryVersion) return;
                if (response.IsFailure())
                {
                    if (response.AccessDenied()) ClearAccess();
                    Error = response.DisplayMessage(localizer);
                    IsStale = true;
                    return;
                }
                _removable = removable;
                _selected.IntersectWith(removable);
                Snapshot = response.Data ?? throw new InvalidOperationException("The cleanup query returned no data.");
                _acceptedQuery = query;
                Error = null;
                IsStale = false;
            });
            return true;
        });
    }

    internal Task CheckAccessAsync() => RunAsync(AuthorizeAsync);

    internal Task InspectAsync(JobId id) => RunAsync(async token =>
    {
        if (!Autonomous || !await AuthorizeAsync(token)) return false;
        var response = await facade.PreviewDefinitionCleanupAsync([id], false, token);
        var remove = response.IsSuccess() && await AllowedAsync(JobSchedulerPermissions.RemoveDefinition, id, token);
        var retire = response.IsSuccess() && await CanRetireAsync(id.OwnerKey, token);
        _lifetime.TryApply(() =>
        {
            CanRemoveInspection = remove;
            CanRetireInspection = retire;
            if (response.IsFailure())
            {
                if (response.AccessDenied()) ClearAccess();
                Error = response.DisplayMessage(localizer);
                Inspection = null;
            }
            else Inspection = (response.Data ?? throw new InvalidOperationException("The cleanup preview returned no data.")).Items.Single();
        });
        return true;
    });

    internal void CloseInspection() => _lifetime.TryApply(() =>
    {
        Inspection = null;
        CanRemoveInspection = CanRetireInspection = false;
    });

    internal Task<JobDefinitionCleanupPlan?> PreviewAsync(IReadOnlyList<JobId> ids, bool cancelQueued)
    {
        var frozen = ids.ToArray();
        return RunAsync<JobDefinitionCleanupPlan?>(async token =>
        {
            if (!await AuthorizeAsync(token) || !IsCurrent || !await CanRemoveAsync(frozen, cancelQueued, token)) return null;
            return Accept(await facade.PreviewDefinitionCleanupAsync(frozen, cancelQueued, token));
        }, showBusy: false);
    }

    internal Task<JobOwnerRetirementPreview?> PreviewRetirementAsync(string owner) => RunAsync<JobOwnerRetirementPreview?>(async token =>
    {
        if (!await AuthorizeAsync(token) || !IsCurrent || !await RequireRetirementAsync(owner, token)) return null;
        return Accept(await facade.PreviewOwnerRetirementAsync(owner, token));
    }, showBusy: false);

    internal Task<JobDefinitionMaintenanceResult?> RemoveAsync(JobDefinitionCleanupPlan plan)
    {
        var request = plan.ToRequest();
        return RunAsync<JobDefinitionMaintenanceResult?>(async token =>
        {
            if (!await AuthorizeAsync(token) || !IsCurrent ||
                !await CanRemoveAsync(request.Targets.Select(target => target.Id), request.CancelQueued, token)) return null;
            var result = Accept(await facade.RemoveDefinitionsAsync(request, token));
            Record(result, false);
            return result;
        });
    }

    internal Task<JobDefinitionMaintenanceResult?> RetireAsync(JobOwnerRetirementPreview preview) => RunAsync<JobDefinitionMaintenanceResult?>(async token =>
    {
        if (!await AuthorizeAsync(token) || !IsCurrent || !await RequireRetirementAsync(preview.OwnerKey, token)) return null;
        var result = Accept(await facade.RetireOwnerAsync(preview.OwnerKey, preview.Stamp, token));
        Record(result, true);
        return result;
    });

    private void Record(JobDefinitionMaintenanceResult? result, bool retirement) => _lifetime.TryApply(() =>
    {
        if (result?.Status != JobDefinitionMaintenanceStatus.Applied) return;
        Receipt = result;
        ReceiptIsRetirement = retirement;
        foreach (var id in result.Definitions) _selected.Remove(id);
        Inspection = null;
        // A successful mutation invalidates the old inventory until the next accepted capture.
        IsStale = true;
    });

    private T? Accept<T>(Result<T> response) where T : class
    {
        var value = response.Data;
        if (!response.IsFailure()) return value;
        _lifetime.TryApply(() => OperationError = response.DisplayMessage(localizer));
        return null;
    }

    private async Task<bool> AuthorizeAsync(CancellationToken token)
    {
        bool authorized;
        try
        {
            authorized = (await access.EvaluateAsync(JobSchedulerPermissions.View, ct: token)).IsAllowed;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            authorized = false;
            _lifetime.TryApply(() => Error = OperationError = localizer["Cleanup:Unavailable"]);
        }
        token.ThrowIfCancellationRequested();
        return _lifetime.TryApply(() =>
        {
            AccessChecked = true;
            IsAuthorized = authorized;
            if (!authorized)
            {
                ClearAccess();
                OperationError ??= localizer["Access:ActionDenied"];
            }
        }) && authorized;
    }

    private void ClearAccess()
    {
        IsAuthorized = CanRetireInspection = CanRemoveInspection = false;
        Snapshot = null;
        Inspection = null;
        Receipt = null;
        _removable.Clear();
        _selected.Clear();
    }

    private async Task<bool> AllowedAsync(string permission, JobId id, CancellationToken token) =>
        (await access.EvaluateAsync(permission,
            new JobAuthorizationResource(options.SchedulerScopeKey, id.OwnerKey, id.JobKey), token)).IsAllowed;

    private async Task<bool> CanRetireAsync(string owner, CancellationToken token) =>
        (await access.EvaluateAsync(JobSchedulerPermissions.RetireOwner,
            new JobAuthorizationResource(options.SchedulerScopeKey, owner), token)).IsAllowed;

    private async Task<bool> RequireRetirementAsync(string owner, CancellationToken token)
    {
        if (await CanRetireAsync(owner, token)) return true;
        _lifetime.TryApply(() => OperationError = localizer["Access:ActionDenied"]);
        return false;
    }

    private async Task<bool> CanRemoveAsync(IEnumerable<JobId> ids, bool cancelQueued, CancellationToken token)
    {
        foreach (var id in ids)
        {
            if (await AllowedAsync(JobSchedulerPermissions.RemoveDefinition, id, token) &&
                (!cancelQueued || await AllowedAsync(JobSchedulerPermissions.Cancel, id, token))) continue;
            _lifetime.TryApply(() => OperationError = localizer["Access:ActionDenied"]);
            return false;
        }
        return true;
    }

    private async Task<T?> RunAsync<T>(Func<CancellationToken, Task<T>> operation, bool showBusy = true)
    {
        try
        {
            var pending = _lifetime.RunAsync(async token =>
            {
                await _operations.WaitAsync(token);
                try
                {
                    // Native decisions own preview progress; keep their opener focusable while its trap mounts.
                    _lifetime.TryApply(() => { Busy = showBusy; OperationError = null; });
                    return await operation(token);
                }
                finally
                {
                    _lifetime.TryApply(() => Busy = false);
                    _operations.Release();
                }
            });
            // Subscribers may reenter this state. The producer must never wait for them while holding the gate.
            await NotifyAsync();
            return await pending;
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired) { return default; }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            // An unavailable authorization service cannot leave previously accepted privileges actionable.
            _lifetime.TryApply(() => { ClearAccess(); IsStale = true; OperationError = Error = localizer["Cleanup:LoadFailed"]; });
            return default;
        }
        finally { await NotifyAsync(); }
    }

    private async Task NotifyAsync()
    {
        foreach (var handler in _lifetime.SnapshotHandlers(Changed)) await handler();
    }

    public ValueTask DisposeAsync() => _lifetime.RetireAsync(_operations.Dispose);
}
