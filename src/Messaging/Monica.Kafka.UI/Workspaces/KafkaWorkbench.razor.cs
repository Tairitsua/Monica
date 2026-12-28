using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using Monica.UI.Routing;
using Monica.UI.Shared.Components.Visual;
using Microsoft.Extensions.Logging;
using Monica.EventBus.Kafka.Models;
using Monica.Kafka.UI.Pages;
using Monica.Kafka.UI.Dialogs;
using Monica.Kafka.UI.State;
using Monica.Kafka.UI.Support;
using Monica.UI.Icons;
using Monica.UI.Authorization;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Kafka.UI.Workspaces;

/// <summary>Composes a routed Kafka task and owns its operations, dialogs, and sampler session.</summary>
public partial class KafkaWorkbench
{
    private const string INSPECTOR_FOCUS_ASSET = "_content/Monica.Kafka.UI/js/inspector-focus.js";

    /// <summary>Gets or sets the task selected by the route wrapper.</summary>
    [Parameter] public KafkaWorkspace Workspace { get; set; }
    /// <summary>Gets or sets an exact portable cluster identity, including an unavailable identity.</summary>
    [Parameter] public string? ClusterId { get; set; }

    [Inject] private IJSRuntime JS { get; set; } = null!;
    [Inject] private IPageAccess PageAccess { get; set; } = null!;
    [Inject] private ILogger<KafkaWorkbench> Logger { get; set; } = null!;
    private readonly object _workSync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<Task> _operations = [];
    private readonly HashSet<MoDialogSession> _dialogs = [];
    private KafkaWorkbenchSession _session = null!;
    private Task? _retirement;
    private bool _commandBusy;
    private bool _dialogInteraction;
    private volatile bool _retired;
    /// <summary>Redacted configuration restored when the prerendered route becomes interactive.</summary>
    [PersistentState] public KafkaWorkbenchConfiguration? PrerenderedConfiguration { get; set; }

    private int _startedEvidenceRevision;
    private bool _initializationStarted;
    private bool _canOpenDataChannels;
    private bool _canOpenEventBus;
    private string? _resolvedChannelLocation;
    private ElementReference _workbenchRoot;
    private Task<IJSObjectReference>? _inspectorFocus;
    private bool _inspectorWasOpen;
    private KafkaPageState State => _session.State;
    private bool InteractionBusy => !_dialogInteraction && IsWorking;
    private bool IsWorking => _commandBusy || State.IsBusy;

    private static readonly (KafkaWorkspace Workspace, string Icon)[] NavigationItems =
    [
        (KafkaWorkspace.Overview, MoIcons.Dashboard),
        (KafkaWorkspace.Clusters, MoIcons.Server),
        (KafkaWorkspace.Topics, MoIcons.Folder),
        (KafkaWorkspace.ConsumerGroups, MoIcons.Users),
        (KafkaWorkspace.Performance, MoIcons.HeartPulse)
    ];

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        _session = SessionFactory.Create(Workspace);
        _session.PerformancePolling.StateChanged += OnSamplingChanged;
        Navigation.LocationChanged += OnLocationChanged;
    }

    /// <inheritdoc />
    protected override Task OnParametersSetAsync()
    {
        // Route wrappers key this owner by exact context, so a query transition retires its work.
        if (_initializationStarted) return Task.CompletedTask;
        _initializationStarted = true;
        var requested = ClusterId;
        return TrackAsync(async () =>
        {
            await State.InitializeAsync(requested, PrerenderedConfiguration, RendererInfo.IsInteractive, _lifetime.Token);
            PrerenderedConfiguration = !RendererInfo.IsInteractive && State.HasLoadedConfiguration
                ? new KafkaWorkbenchConfiguration(State.Integration, State.Clusters)
                : null;
            _canOpenDataChannels = await PageAccess.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.ChannelStatus, _lifetime.Token);
            _canOpenEventBus = await PageAccess.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.EventSubscriptions, _lifetime.Token);
        });
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_retired) return;
        try
        {
            if (await TryOpenLocalChannelTargetAsync()) return;
            if (State.HasInitialized && !IsWorking && _startedEvidenceRevision != State.EvidenceRevision)
            {
                _startedEvidenceRevision = State.EvidenceRevision;
                _ = TrackAsync(async () =>
                {
                    await State.LoadSupplementalEvidenceAsync(_lifetime.Token);
                    if (!_retired) StateHasChanged();
                });
            }
            if (firstRender)
            {
                _inspectorFocus = JS.InvokeAsync<IJSObjectReference>(JsModuleSession.DocumentResolver, $"./{INSPECTOR_FOCUS_ASSET}").AsTask();
                var module = await _inspectorFocus;
                if (_retired) return;
                await module.InvokeVoidAsync("watch", _workbenchRoot);
            }

            var isOpen = InspectTarget is not null;
            var restoreOpener = _inspectorWasOpen && !isOpen;
            _inspectorWasOpen = isOpen;
            if (!_retired && restoreOpener && _inspectorFocus is { } focus)
                await (await focus).InvokeVoidAsync("restore", _workbenchRoot);
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) when (_retired) { }
        catch (ObjectDisposedException) when (_retired) { }
    }

    private async Task<bool> TryOpenLocalChannelTargetAsync()
    {
        if (Workspace != KafkaWorkspace.Clusters || !State.HasLoadedConfiguration ||
            KafkaWorkbenchQuery.Get(Navigation, "fromChannel") is not { Length: > 0 } channel ||
            KafkaWorkbenchQuery.Get(Navigation, "target") is not ("group" or "topic") ||
            _resolvedChannelLocation == Navigation.Uri)
        {
            return false;
        }

        var location = Navigation.Uri;
        _resolvedChannelLocation = location;
        var kind = KafkaWorkbenchQuery.Get(Navigation, "target");
        var topic = KafkaWorkbenchQuery.Get(Navigation, "fromTopic");
        var group = KafkaWorkbenchQuery.Get(Navigation, "fromGroup");
        var matches = State.Integration.Bindings
            .Where(binding => binding.ChannelId == channel && binding.ClusterId is not null &&
                (topic is null || binding.Topic == topic) &&
                (kind != "group" || group is null || binding.GroupId == group) &&
                State.Clusters.Any(cluster => cluster.Config.ClusterId == binding.ClusterId))
            .Select(binding => (binding.ClusterId, Subject: kind == "group" ? binding.GroupId : binding.Topic))
            .Where(match => !string.IsNullOrEmpty(match.Subject))
            .Distinct()
            .Take(2)
            .ToArray();
        if (matches.Length != 1) return false;

        var allowed = kind == "group"
            ? await PageAccess.IsAuthorizedAsync<KafkaConsumerGroupsPage>(_lifetime.Token)
            : await PageAccess.IsAuthorizedAsync<KafkaTopicsPage>(_lifetime.Token);
        if (!allowed || _retired || location != Navigation.Uri) return false;

        var match = matches[0];
        var target = kind == "group" ? WorkbenchRoutes.KafkaGroups : WorkbenchRoutes.KafkaTopics;
        Navigation.NavigateTo(QueryHelpers.AddQueryString(target.TrimStart('/'), new Dictionary<string, string?>
        {
            ["cluster"] = match.ClusterId,
            ["inspect"] = $"{kind}:{match.Subject}"
        }), replace: true);
        return true;
    }

    private string WorkspaceUrl(KafkaWorkspace workspace)
    {
        var path = workspace switch
        {
            KafkaWorkspace.Clusters => WorkbenchRoutes.KafkaClusters,
            KafkaWorkspace.Topics => WorkbenchRoutes.KafkaTopics,
            KafkaWorkspace.ConsumerGroups => WorkbenchRoutes.KafkaGroups,
            KafkaWorkspace.Performance => WorkbenchRoutes.KafkaPerformance,
            _ => WorkbenchRoutes.Kafka
        };
        path = path.TrimStart('/');
        var id = State.SelectedClusterId ?? ClusterId;
        return id is null ? path : $"{path}?cluster={Uri.EscapeDataString(id)}";
    }

    private Task RefreshAsync() => CommandAsync(async () =>
    {
        var previous = State.SelectedClusterId;
        await State.RefreshAsync(_lifetime.Token);
        NotifyOutcome(string.IsNullOrWhiteSpace(State.ErrorMessage), "Page:Messages:RefreshSucceeded");
        if (!_retired && !string.Equals(previous, State.SelectedClusterId, StringComparison.Ordinal))
            Navigation.NavigateTo(WorkspaceUrl(Workspace));
    });

    private string ClusterStatus => State.IsSelectedClusterUnavailable ? "missing" : KafkaWorkspaceEvidence.ClusterStatus(State.SelectedCluster);
    private DateTimeOffset? CapturedAt => State.LastPerformanceCapturedAt ??
        (ClusterStatus is "reachable" or "failed" ? State.SelectedCluster?.CapturedAt : null);
    private string? InspectTarget => KafkaWorkbenchQuery.Get(Navigation, "inspect");

    private string? StaleEvidence => Workspace switch
    {
        KafkaWorkspace.Topics when State.HasLoadedTopics => State.TopicsError,
        KafkaWorkspace.ConsumerGroups when State.HasLoadedConsumerGroups => State.ConsumerGroupsError,
        KafkaWorkspace.Performance when State.LatestPerformance is not null && State.LastPerformanceAttemptedAt != State.LastPerformanceCapturedAt => State.PerformanceSamplingError,
        KafkaWorkspace.Overview when State.HasLoadedTopics || State.HasLoadedConsumerGroups => State.TopicsError ?? State.ConsumerGroupsError,
        _ => null
    };

    private (int Count, MoVisualRole Role) Attention(KafkaWorkspace workspace, int topicFaults, int groupAttention)
    {
        return workspace switch
        {
            KafkaWorkspace.Clusters => (State.Clusters.Count(c => KafkaWorkspaceEvidence.ClusterStatus(c) == "failed"), MoVisualRole.Error),
            KafkaWorkspace.Topics => (topicFaults, MoVisualRole.Error),
            KafkaWorkspace.ConsumerGroups => (groupAttention, MoVisualRole.Warning),
            KafkaWorkspace.Overview => (topicFaults + groupAttention, MoVisualRole.Warning),
            KafkaWorkspace.Performance => (State.PerformanceSamplingError is null ? 0 : 1, MoVisualRole.Warning),
            _ => (0, MoVisualRole.Neutral)
        };
    }

    private void CloseInspector() => KafkaWorkbenchQuery.Set(Navigation, ("inspect", null), ("tab", null), ("topic", null), ("group", null));
    private void OnLocationChanged(object? sender, LocationChangedEventArgs args) => OnSamplingChanged();

    private Task SelectClusterAsync(KafkaClusterSummary cluster) => SelectContextAsync(cluster.Config.ClusterId);

    private Task SelectContextAsync(string? clusterId)
    {
        if (clusterId is not null && !IsWorking)
        {
            Navigation.NavigateTo(KafkaWorkbenchQuery.With(Navigation, ("cluster", clusterId), ("inspect", null), ("tab", null), ("topic", null), ("group", null)));
        }
        return Task.CompletedTask;
    }

    private Task TestClusterAsync(KafkaClusterSummary cluster) => ProbeClusterAsync(cluster, select: true);
    private Task ProbeClusterAsync(KafkaClusterSummary cluster) => ProbeClusterAsync(cluster, select: false);

    private Task ProbeClusterAsync(KafkaClusterSummary cluster, bool select) => CommandAsync(async () =>
    {
        var id = cluster.Config.ClusterId;
        var success = await State.TestClusterAsync(id, select, _lifetime.Token);
        NotifyOutcome(success, "Clusters:Messages:TestSucceeded");
        if (success && select && !_retired && ClusterId != id) Navigation.NavigateTo(WorkspaceUrl(Workspace));
    });

    private Task ProbeBatchAsync(IReadOnlyList<KafkaClusterSummary> clusters) => CommandAsync(async () =>
    {
        var reached = 0;
        foreach (var cluster in clusters)
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            if (await State.TestClusterAsync(cluster.Config.ClusterId, activate: false, _lifetime.Token)) reached++;
            if (!_retired) StateHasChanged();
        }
        if (!_retired) Notifications.Publish(L["Replica:BatchResult", reached, clusters.Count], reached == clusters.Count ? MoNoticeKind.Success : MoNoticeKind.Warning);
    });

    private Task OpenCreateClusterAsync() => EditClusterAsync(null);
    private Task OpenEditClusterAsync(KafkaClusterSummary cluster) => EditClusterAsync(cluster.Config.ClusterId);
    private Task EditClusterAsync(string? id) => DialogCommandAsync(async () =>
    {
        var draft = await State.OpenClusterEditorAsync(id, _lifetime.Token);
        if (draft is null || _retired) { ShowError(); return; }

        var result = await OpenOwnedAsync<CreateKafkaClusterDialog>(
            L[id is null ? "Clusters:Dialog:CreateTitle" : "Clusters:Dialog:EditTitle"],
            new Dictionary<string, object?> { [nameof(CreateKafkaClusterDialog.Cluster)] = draft.Cluster });
        if (!_retired && result is { Accepted: true, Value: KafkaClusterConfig saved })
        {
            var previous = State.SelectedClusterId;
            var success = await State.UpsertClusterAsync(new(saved, draft.Revision, id), _lifetime.Token);
            NotifyClusterWrite(success, "Clusters:Messages:Saved");
            if (success && !_retired && !string.Equals(previous, State.SelectedClusterId, StringComparison.Ordinal))
                Navigation.NavigateTo(WorkspaceUrl(Workspace));
        }
    });

    private Task DeleteClusterAsync(KafkaClusterSummary cluster) => DialogCommandAsync(async () =>
    {
        var draft = await State.OpenClusterEditorAsync(cluster.Config.ClusterId, _lifetime.Token);
        if (draft?.Cluster is not { } config || _retired) { ShowError(); return; }

        if (await ConfirmAsync(L["Clusters:Confirm:DeleteTitle"], L["Clusters:Confirm:DeleteMessage", config.DisplayName], config.ClusterId, L["Common:Actions:Delete"]))
        {
            var success = await State.DeleteClusterAsync(config.ClusterId, draft.Revision, _lifetime.Token);
            NotifyClusterWrite(success, "Clusters:Messages:Deleted");
            if (success && !_retired) Navigation.NavigateTo(WorkspaceUrl(Workspace));
        }
    });

    private void NotifyClusterWrite(bool success, string messageKey)
    {
        if (_retired) return;
        if (success && State.ClusterWriteWarning is { } warning) Notifications.Publish(warning, MoNoticeKind.Warning);
        else NotifyOutcome(success, messageKey);
    }

    private Task OpenCreateTopicAsync()
    {
        var id = State.SelectedClusterId;
        return DialogCommandAsync(async () =>
        {
            if (id is null) return;
            var result = await OpenOwnedAsync<CreateKafkaTopicDialog>(L["Topics:Dialog:CreateTitle"],
                new Dictionary<string, object?>
                {
                    [nameof(CreateKafkaTopicDialog.ClusterId)] = id
                });
            if (!_retired && result is { Accepted: true, Value: KafkaTopicCreateRequest request })
                NotifyOutcome(await State.CreateTopicAsync(request, _lifetime.Token), "Topics:Messages:Created");
        });
    }

    private Task DeleteTopicAsync(KafkaTopicSummary topic) => ConfirmTopicAsync(topic, false);
    private Task ClearMessagesAsync(KafkaTopicSummary topic) => ConfirmTopicAsync(topic, true);
    private Task ConfirmTopicAsync(KafkaTopicSummary topic, bool clear)
    {
        var id = State.SelectedClusterId;
        var name = topic.TopicName;
        return DialogCommandAsync(async () =>
        {
            if (id is null) return;
            var titleKey = clear ? "Topics:Confirm:ClearMessagesTitle" : "Topics:Confirm:DeleteTitle";
            var messageKey = clear ? "Topics:Confirm:ClearMessagesMessage" : "Topics:Confirm:DeleteMessage";
            var actionKey = clear ? "Topics:Actions:ClearMessages" : "Common:Actions:Delete";
            if (!await ConfirmAsync(L[titleKey], L[messageKey, name], $"{id}\n{name}", L[actionKey])) return;
            var success = clear
                ? await State.ClearTopicMessagesAsync(id, name, _lifetime.Token)
                : await State.DeleteTopicAsync(id, name, _lifetime.Token);
            NotifyOutcome(success, clear ? "Topics:Messages:Cleared" : "Topics:Messages:Deleted");
        });
    }

    private Task OpenPartitionsAsync(KafkaTopicSummary topic)
    {
        var id = State.SelectedClusterId;
        var name = topic.TopicName;
        return DialogCommandAsync(async () =>
        {
            if (id is null) return;
            var result = await OpenOwnedAsync<KafkaPartitionDialog>(L["Topics:Dialog:PartitionsTitle"],
                new Dictionary<string, object?>
                {
                    [nameof(KafkaPartitionDialog.Topic)] = topic,
                    [nameof(KafkaPartitionDialog.ClusterId)] = id
                });
            if (!_retired && result is { Accepted: true, Value: int count })
                NotifyOutcome(await State.IncreasePartitionsAsync(id, name, count, _lifetime.Token), "Topics:Messages:PartitionsUpdated");
        });
    }

    private Task OpenRetentionAsync(KafkaTopicSummary topic)
    {
        var id = State.SelectedClusterId;
        var name = topic.TopicName;
        return DialogCommandAsync(async () =>
        {
            if (id is null) return;
            var result = await OpenOwnedAsync<KafkaRetentionDialog>(L["Topics:Dialog:RetentionTitle"],
                new Dictionary<string, object?>
                {
                    [nameof(KafkaRetentionDialog.Topic)] = topic,
                    [nameof(KafkaRetentionDialog.ClusterId)] = id
                });
            if (!_retired && result is { Accepted: true, Value: long retention })
                NotifyOutcome(await State.UpdateRetentionAsync(id, name, retention, _lifetime.Token), "Topics:Messages:RetentionUpdated");
        });
    }

    private Task SetAutomaticCaptureAsync(bool enabled) =>
        CommandAsync(() => State.SetPerformanceAutoRefreshAsync(enabled, _lifetime.Token));

    private Task SetCaptureIntervalAsync(int seconds) =>
        CommandAsync(() => State.SetPerformanceRefreshIntervalAsync(seconds, _lifetime.Token));

    private Task CapturePerformanceAsync() => CommandAsync(async () =>
        NotifyOutcome(await State.CapturePerformanceAsync(_lifetime.Token), "Performance:Messages:Captured"));

    private async Task<bool> ConfirmAsync(string title, string message, string identity, string action)
    {
        var result = await OpenOwnedAsync<KafkaConfirmationDialog>(title, new Dictionary<string, object?>
        {
            [nameof(KafkaConfirmationDialog.Title)] = title,
            [nameof(KafkaConfirmationDialog.Message)] = message,
            [nameof(KafkaConfirmationDialog.Identity)] = identity,
            [nameof(KafkaConfirmationDialog.Action)] = action
        });
        return !_retired && result is { Accepted: true, Value: true };
    }

    private async Task<MoDialogOutcome?> OpenOwnedAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TDialog>(
        string title, Dictionary<string, object?> parameters) where TDialog : IComponent
    {
        if (_retired) return null;
        var dialog = Dialogs.Open<TDialog>(title, parameters);
        lock (_workSync) _dialogs.Add(dialog);
        if (_retired) dialog.Cancel();
        try { return await dialog.Completion; }
        finally { lock (_workSync) _dialogs.Remove(dialog); }
    }

    private void NotifyOutcome(bool success, string successKey)
    {
        if (_retired) return;
        if (success) Notifications.Publish(L[successKey], MoNoticeKind.Success);
        else ShowError();
    }

    private void ShowError()
    {
        if (!_retired) Notifications.Publish(State.ErrorMessage ?? L["Page:Messages:OperationFailed"].Value, MoNoticeKind.Error);
    }

    private Task DialogCommandAsync(Func<Task> action) => CommandAsync(action, dialogInteraction: true);

    private Task CommandAsync(Func<Task> action, bool dialogInteraction = false)
    {
        if (_retired || _commandBusy || State.IsBusy || State.IsLoading) return Task.CompletedTask;
        // Keep native openers focusable through fetch, dialog closure, and the resulting command.
        _dialogInteraction = dialogInteraction;
        _commandBusy = true;
        return TrackAsync(async () =>
        {
            try { await action(); }
            finally { _dialogInteraction = false; if (!_retired) _commandBusy = false; }
        });
    }

    private void OnSamplingChanged() => _ = TrackAsync(() => InvokeAsync(() => { if (!_retired) StateHasChanged(); }));

    private Task TrackAsync(Func<Task> action)
    {
        TaskCompletionSource completion;
        lock (_workSync)
        {
            if (_retired) return Task.CompletedTask;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _operations.Add(completion.Task);
        }
        // Sampler notifications acquire this gate; never call the sampler while holding it.
        _ = CompleteTrackedAsync(action, completion);
        return completion.Task;
    }

    private async Task ExecuteAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) when (_retired || _lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Logger.LogError(exception, "The Kafka workspace operation failed.");
            if (_retired) throw;
            Notifications.Publish(L["Page:Messages:OperationFailed"], MoNoticeKind.Error);
        }
    }

    private async Task CompleteTrackedAsync(Func<Task> action, TaskCompletionSource completion)
    {
        try { await ExecuteAsync(action); completion.TrySetResult(); }
        catch (Exception exception) { completion.TrySetException(exception); }
        finally { lock (_workSync) _operations.Remove(completion.Task); }
    }

    /// <summary>Stops admission, cancels provider work, closes and drains every produced dialog, then retires the session.</summary>
    /// <remarks>Repeated calls share one completion; retirement reports observed cleanup failures after all admitted work drains.</remarks>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        lock (_workSync)
        {
            if (_retirement is not null) return new ValueTask(_retirement);
            _retired = true;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _retirement = completion.Task;
        }
        _ = CompleteRetirementAsync(completion);
        return new ValueTask(completion.Task);
    }

    private async Task CompleteRetirementAsync(TaskCompletionSource completion)
    {
        try { await RetireAsync(); completion.TrySetResult(); }
        catch (Exception exception) { completion.TrySetException(exception); }
    }

    private static async Task DisposeInteropAsync(Task<IJSObjectReference> import)
    {
        try { await (await import).DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }

    private async Task RetireAsync()
    {
        Navigation.LocationChanged -= OnLocationChanged;
        _session.PerformancePolling.StateChanged -= OnSamplingChanged;
        var failures = new List<Exception>();
        await ObserveRetirementAsync(_lifetime.CancelAsync());
        MoDialogSession[] dialogs;
        Task[] operations;
        lock (_workSync) { dialogs = _dialogs.ToArray(); operations = _operations.ToArray(); }
        foreach (var dialog in dialogs)
        {
            try { dialog.Cancel(); }
            catch (Exception exception) { failures.Add(exception); }
        }
        foreach (var operation in operations) await ObserveRetirementAsync(operation);
        if (_inspectorFocus is { } import) await ObserveRetirementAsync(DisposeInteropAsync(import));
        try { await ObserveRetirementAsync(_session.DisposeAsync().AsTask()); }
        finally { _lifetime.Dispose(); }
        if (failures.Count > 0) throw new AggregateException("Kafka workspace retirement failed.", failures);

        async Task ObserveRetirementAsync(Task task)
        {
            try { await task; }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception exception) { failures.Add(exception); }
        }
    }
}
