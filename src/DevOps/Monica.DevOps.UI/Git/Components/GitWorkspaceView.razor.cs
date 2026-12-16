using Monica.UI.Authorization;
using Monica.Modules;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Monica.Core.Results;
using Monica.DevOps.Git.Facades;
using Monica.DevOps.Git.Models;
using Monica.DevOps.UI.Git.State;
using Monica.DevOps.UI.Git.Support;
using Monica.DevOps.UI.Localization;
using Monica.UI.Shared.Services;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.DevOps.UI.Git.Components;

/// <summary>Composes each routed view and owns its detail reads and native confirmation lifetime.</summary>
public partial class GitWorkspaceView
{
    [Inject] private PermissionViewState Permissions { get; set; } = default!;
    [Inject] private GitWorkspaceController Workspace { get; set; } = default!;
    [Inject] private GitFacade Facade { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IStringLocalizer<GitResource> L { get; set; } = default!;
    [Inject] private MoTimeFormatter Clock { get; set; } = default!;
    [Inject] private MoDialogs Dialogs { get; set; } = default!;
    [Inject] private MoNotifications Notifications { get; set; } = default!;
    [Inject] private ILogger<GitWorkspaceView> Logger { get; set; } = default!;

    /// <summary>Identifies the active Git workspace route.</summary>
    [Parameter] public GitWorkspacePageKind Kind { get; set; }

    private GitWorkspaceText Text { get; set; } = default!;
    private GitWorkspaceRoute Route { get; set; } = default!;
    private GitWorkspaceModel Model { get; set; } = default!;
    private readonly HashSet<Task> _detailTasks = [];
    private GitRepositoryStatus? _detail;
    private GitSyncHistorySnapshot? _detailHistory;
    private string? _detailId;
    private string? _detailError;
    private string? _detailHistoryError;
    private string? _sheetOrigin;
    private string? _previousUrl;
    private long _detailGeneration;
    private bool _loadingDetail;
    private bool _retired;
    private bool _refreshWhenIdle;
    private Task? _confirmation;
    private Task? _retirement;
    private GitCommandScope? _commandScope;
    private DevOpsDialogOwner _decisions = null!;

    private string Heading => L[Kind switch
    {
        GitWorkspacePageKind.History => "Pages:GitSyncHistory:Title",
        GitWorkspacePageKind.Credentials => "Pages:GitCredentials:Title",
        _ => "Pages:GitRepositories:Title"
    }];
    private bool HasObservation => Kind switch
    {
        GitWorkspacePageKind.History => Workspace.History is not null,
        GitWorkspacePageKind.Credentials => Workspace.MetadataObservedAt.HasValue,
        _ => Workspace.RepositoriesObservedAt.HasValue
    };
    private bool HasFailure => Kind switch
    {
        GitWorkspacePageKind.History => Workspace.HistoryFailure is not null,
        GitWorkspacePageKind.Credentials => Workspace.MetadataFailure is not null,
        _ => Workspace.RepositoryFailure is not null
    };
    private GitRepositoryStatus? RepositoryDetail => Route.Repository is { } id
        ? (Kind == GitWorkspacePageKind.Repositories || Workspace.Operation?.HasStarted == true
            ? Workspace.Repositories.FirstOrDefault(repository => GitWorkspaceModel.Ids.Equals(repository.Id, id))
            : null) ?? (GitWorkspaceModel.Ids.Equals(id, _detailId) ? _detail : null)
        : null;

    protected override async Task OnInitializedAsync()
    {
        _decisions = new(Dialogs);
        Route = new(Navigation, Kind);
        Text = new(L, Workspace.Privacy);
        Model = new(Workspace, Kind);
        _previousUrl = Navigation.Uri;
        Workspace.Changed += OnWorkspaceChanged;
        Navigation.LocationChanged += OnLocationChanged;
        if (Workspace.IsBusy)
            _refreshWhenIdle = true;
        else
            await RefreshAsync();

        if (!_retired)
            await UpdateDetailAsync();
    }

    internal const string ActivityModule = "./_content/Monica.DevOps.UI/Git/git-activity.js";

    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender && Kind != GitWorkspacePageKind.Credentials
            ? TrackDetailAsync(() => JS.InvokeVoidAsync("import", ActivityModule).AsTask())
            : Task.CompletedTask;

    private async Task RefreshAsync()
    {
        if (_retired) return;
        var credentials = await Permissions.EvaluateAsync(GitPermissions.ManageCredentials);
        if (_retired) return;
        await (Kind switch
        {
            GitWorkspacePageKind.History => Workspace.RefreshHistoryAsync(credentials.IsAllowed),
            GitWorkspacePageKind.Credentials => Workspace.RefreshMetadataAsync(),
            _ => Workspace.RefreshAsync(credentials.IsAllowed)
        });
    }

    private void OnWorkspaceChanged()
    {
        if (_retired) return;
        Model = new(Workspace, Kind);
        StateHasChanged();
        if (_refreshWhenIdle && !Workspace.IsBusy)
        {
            _refreshWhenIdle = false;
            _ = TrackDetailAsync(RefreshAsync);
        }
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (_retired) return;
        var path = Navigation.ToAbsoluteUri(args.Location).AbsolutePath.TrimEnd('/');
        var expected = Navigation.ToAbsoluteUri(GitWorkspaceRoute.Href(Kind)).AbsolutePath;
        if (!string.Equals(path, expected, StringComparison.OrdinalIgnoreCase)) return;

        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(Navigation.ToAbsoluteUri(_previousUrl ?? args.Location).Query);
        var wasOpen = query.ContainsKey("event") || query.ContainsKey("inspectCred")
            || query.ContainsKey(Kind == GitWorkspacePageKind.History ? "inspectRepo" : "repo");
        if (Route.HasEvidence && !wasOpen)
            _sheetOrigin = _previousUrl;
        if (!Route.HasEvidence)
            _sheetOrigin = null;
        _previousUrl = args.Location;

        _ = InvokeAsync(() => TrackDetailAsync(async () =>
        {
            if (_retired) return;
            StateHasChanged();
            await UpdateDetailAsync();
        }));
    }

    private Task UpdateDetailAsync(bool force = false)
    {
        var id = Route.Repository;
        if (GitWorkspaceModel.Ids.Equals(id, _detailId) && !force) return Task.CompletedTask;
        var generation = ++_detailGeneration;
        _detailId = id;
        _detail = null;
        _detailError = null;
        _detailHistory = null;
        _detailHistoryError = null;
        _loadingDetail = false;
        if (id is null || Kind == GitWorkspacePageKind.Repositories && Workspace.RepositoriesObservedAt.HasValue)
            return Task.CompletedTask;

        _loadingDetail = true;
        return TrackDetailAsync(async () =>
        {
            var result = await Facade.GetRepositoryAsync(id);
            if (!IsCurrent()) return;
            if (result.IsSuccess() && result.Data is { } repository)
            {
                _detail = repository;
                if (Kind == GitWorkspacePageKind.Credentials)
                {
                    var history = await Facade.GetSyncHistoryAsync();
                    if (!IsCurrent()) return;
                    if (history.IsSuccess()) _detailHistory = history.Data;
                    else _detailHistoryError = history.Message;
                }
            }
            else
            {
                _detailError = result.Message;
            }

            _loadingDetail = false;
            StateHasChanged();
        });

        bool IsCurrent() => !_retired && generation == _detailGeneration;
    }

    private void CloseEvidence()
    {
        if (_retired) return;
        var target = Route.WithoutEvidence();
        Navigation.NavigateTo(target, replace: _sheetOrigin is null);
    }

    private Task ConfirmAsync((GitCommandKind Kind, GitRepositoryStatus Repository) command) =>
        ConfirmAsync(command.Kind, command.Repository);

    private Task ConfirmAsync(GitCommandKind kind, GitRepositoryStatus? repository)
    {
        if (_retired || !Workspace.TryBeginCommand(kind, repository, out var scope) || scope is null)
            return Task.CompletedTask;

        _commandScope = scope;
        return _confirmation = ConfirmCoreAsync(scope);
    }

    private async Task ConfirmCoreAsync(GitCommandScope scope)
    {
        try
        {
            var targets = scope.Targets.Select(target => new GitOperationConfirmTarget(
                Text.Safe(target.Id), Text.Safe(target.ResolvedLocalPath), Text.Safe(target.ConfiguredBranch),
                Text.Safe(target.ResolvedBranch), target.IsDirty, target.IsAvailable, Text.Safe(target.RemoteUrl))
            {
                State = target.State,
                HasError = target.HasError
            }).ToArray();
            var title = L[scope.Kind switch
            {
                GitCommandKind.SyncAll => "Workspace:Confirm:SyncAllTitle",
                GitCommandKind.DeleteLocal => "Workspace:Confirm:DeleteTitle",
                _ => "Workspace:Confirm:SyncTitle"
            }];
            var result = await _decisions.ShowAsync<GitOperationConfirmDialog>(title, new()
            {
                [nameof(GitOperationConfirmDialog.Kind)] = scope.Kind,
                [nameof(GitOperationConfirmDialog.Targets)] = targets
            }, new() { Width = "60rem" });
            if (_retired || result is not { Accepted: true, Value: true }) return;

            await Workspace.ExecuteAsync(scope);
            if (_retired || Workspace.Outcome is not { } outcome) return;
            var failures = outcome.SyncResults.Count(item => !item.Success)
                + (outcome.DeleteResult?.Success == false || outcome.FacadeError is not null ? 1 : 0);
            var successes = outcome.SyncResults.Count(item => item.Success) + (outcome.DeleteResult?.Success == true ? 1 : 0);
            Notifications.Publish(Text.T("GitWorkbench:OperationCounts", successes, failures), failures == 0 ? MoNoticeKind.Success : MoNoticeKind.Error);
            if (Kind != GitWorkspacePageKind.Repositories && Route.Repository is not null)
                await UpdateDetailAsync(force: true);
        }
        catch (Exception exception)
        {
            Logger.LogError("Git workspace command failed: {Detail}", Text.Safe(exception.Message));
            if (!_retired)
                Notifications.Publish(L["Workspace:Repositories:OperationFailed", Text.Safe(exception.Message)], MoNoticeKind.Error);
        }
        finally
        {
            _commandScope = null;
            if (!scope.HasStarted) Workspace.CancelCommand(scope);
        }
    }

    private Task TrackDetailAsync(Func<Task> operation)
    {
        if (_retired) return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _detailTasks.Add(completion.Task);
        _ = CompleteAsync();
        return completion.Task;

        async Task CompleteAsync()
        {
            try
            {
                await operation();
            }
            catch (JSDisconnectedException)
            {
                // The circuit is no longer serving this component.
            }
            catch (OperationCanceledException) when (_retired) { }
            catch (Exception exception)
            {
                Logger.LogError("Git workspace evidence could not be updated: {Detail}", Text.Safe(exception.Message));
            }
            finally
            {
                _detailTasks.Remove(completion.Task);
                completion.TrySetResult();
            }
        }
    }

    /// <summary>Closes the routed confirmation and joins admitted route work. DI owns the shared circuit state.</summary>
    public ValueTask DisposeAsync() => new(_retirement ??= RetireAsync());

    private async Task RetireAsync()
    {
        _retired = true;
        _detailGeneration++;
        Navigation.LocationChanged -= OnLocationChanged;
        Workspace.Changed -= OnWorkspaceChanged;
        if (_commandScope is { HasStarted: false } scope) Workspace.CancelCommand(scope);
        var decisions = _decisions.DisposeAsync().AsTask();
        await Task.WhenAll(_detailTasks.Append(_confirmation ?? Task.CompletedTask).Append(decisions));
    }
}
