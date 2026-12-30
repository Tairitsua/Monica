using Monica.Configuration.Models;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Localization;
using Monica.Core.Configuration;
using Monica.Core.Results;
using Monica.EventBus.Kafka.Facades;
using Monica.Kafka.UI.Localization;
using Monica.EventBus.Kafka.Models;
using Monica.Kafka.UI.Workspaces;

namespace Monica.Kafka.UI.State;

/// <summary>
/// Page state for the Kafka EventBus console.
/// </summary>
public sealed class KafkaPageState(
    KafkaConsoleFacade facade,
    KafkaPerformancePollingState performancePollingState,
    IStringLocalizer<EventBusKafkaResource> localizer)
{
    internal ConcurrentDictionary<string, KafkaClusterEvidence> Evidence { get; init; } = new(StringComparer.Ordinal);
    internal KafkaWorkspace Workspace { get; init; } = KafkaWorkspace.Overview;
    internal int EvidenceRevision { get; private set; }
    internal bool CanCapturePerformance => SelectedClusterId is { } id && performancePollingState.IsActiveFor(id);
    private KafkaClusterEvidence? _selectedEvidence;

    internal IReadOnlyList<KafkaPerformanceObservation> PerformanceHistory => performancePollingState.History;

    private string? _topicsClusterId;
    private string? _consumerGroupsClusterId;
    private int _busyOperations;

    /// <summary>Gets whether initialization has completed, including a failed initial load.</summary>
    public bool HasInitialized { get; private set; }

    /// <summary>Gets whether integration and cluster configuration have been loaded successfully.</summary>
    public bool HasLoadedConfiguration { get; private set; }

    /// <summary>Gets whether matching selected-cluster broker, topic and group metadata has been verified.</summary>
    public bool HasDashboardSnapshot { get; private set; }

    /// <summary>Gets whether topics were successfully loaded for the exact selected cluster, including an empty inventory.</summary>
    public bool HasLoadedTopics => string.Equals(_topicsClusterId, SelectedClusterId, StringComparison.Ordinal) && _topicsClusterId is not null;

    /// <summary>Gets whether consumer groups were successfully loaded for the exact selected cluster, including an empty inventory.</summary>
    public bool HasLoadedConsumerGroups => string.Equals(_consumerGroupsClusterId, SelectedClusterId, StringComparison.Ordinal) && _consumerGroupsClusterId is not null;

    /// <summary>Gets the latest topic reload error, retaining earlier matching-cluster evidence when available.</summary>
    public string? TopicsError { get; private set; }

    /// <summary>Gets the latest consumer-group reload error, retaining earlier matching-cluster evidence when available.</summary>
    public string? ConsumerGroupsError { get; private set; }

    /// <summary>Gets the latest cached performance-evidence reload error.</summary>
    public string? LatestPerformanceError { get; private set; }

    /// <summary>Gets the exact route or explicitly selected cluster identity; missing identities are not substituted.</summary>
    public string? RequestedClusterId { get; private set; }

    /// <summary>Gets whether an explicitly requested cluster is absent from the successfully loaded configuration.</summary>
    public bool IsSelectedClusterUnavailable => HasLoadedConfiguration && SelectedClusterId is not null && SelectedCluster is null;

    /// <summary>
    /// Current integration snapshot.
    /// </summary>
    public KafkaIntegrationSnapshot Integration { get; private set; } = new();

    /// <summary>
    /// Visible Kafka clusters.
    /// </summary>
    public List<KafkaClusterSummary> Clusters { get; private set; } = [];

    /// <summary>
    /// Selected cluster dashboard.
    /// </summary>
    public KafkaDashboardSnapshot Dashboard { get; private set; } = new();

    /// <summary>
    /// Topics for the selected cluster.
    /// </summary>
    public List<KafkaTopicSummary> Topics { get; private set; } = [];

    /// <summary>
    /// Consumer groups for the selected cluster.
    /// </summary>
    public List<KafkaConsumerGroupSummary> ConsumerGroups { get; private set; } = [];

    /// <summary>
    /// Latest performance snapshot, including captures produced by the live sampler.
    /// </summary>
    public KafkaPerformanceSnapshot? LatestPerformance
    {
        get
        {
            var snapshot = performancePollingState.LatestSnapshot ?? Dashboard.LatestPerformance;
            return snapshot?.HasMetadataSnapshot == true &&
                   string.Equals(snapshot.ClusterId, SelectedClusterId, StringComparison.Ordinal)
                ? snapshot
                : null;
        }
    }

    /// <summary>
    /// Current retained-message inventory from the latest live sample or topic enrichment.
    /// </summary>
    public long? TotalRetainedMessageCount =>
        LatestPerformance is { TopicMetrics.Count: > 0 } latest
            ? latest.TotalRetainedMessageCount
            : Dashboard.TotalRetainedMessageCount;

    /// <summary>
    /// Current topic count from the latest live metadata sample or dashboard snapshot.
    /// </summary>
    /// <remarks>Interpret this count only when <see cref="HasDashboardSnapshot"/> is true or <see cref="LatestPerformance"/> exists.</remarks>
    public int CurrentTopicCount => LatestPerformance?.TopicCount ?? Dashboard.TopicCount;

    /// <summary>
    /// Current consumer-group count from the latest live metadata sample or dashboard snapshot.
    /// </summary>
    /// <remarks>Interpret this count only when <see cref="HasDashboardSnapshot"/> is true or <see cref="LatestPerformance"/> exists.</remarks>
    public int CurrentConsumerGroupCount => LatestPerformance?.ConsumerGroupCount ?? Dashboard.ConsumerGroupCount;

    /// <summary>
    /// Current broker count from the latest live metadata sample or dashboard snapshot.
    /// </summary>
    /// <remarks>Interpret this count only when <see cref="HasDashboardSnapshot"/> is true or <see cref="LatestPerformance"/> exists.</remarks>
    public int CurrentBrokerCount => LatestPerformance?.BrokerCount ?? Dashboard.BrokerCount;

    /// <summary>
    /// Whether live performance sampling is enabled.
    /// </summary>
    public bool IsPerformanceAutoRefreshEnabled => performancePollingState.IsAutomaticRefreshEnabled;

    /// <summary>
    /// Current live performance refresh interval in seconds.
    /// </summary>
    public int PerformanceRefreshIntervalSeconds => performancePollingState.RefreshIntervalSeconds;

    /// <summary>
    /// Whether a live performance sample is in progress.
    /// </summary>
    public bool IsPerformanceSampling => performancePollingState.IsSampling;

    /// <summary>
    /// Timestamp of the latest completed live performance sample.
    /// </summary>
    public DateTimeOffset? LastPerformanceCapturedAt => performancePollingState.LastCapturedAt;

    /// <summary>Gets the latest completed performance attempt time, including failures.</summary>
    public DateTimeOffset? LastPerformanceAttemptedAt => performancePollingState.LastAttemptedAt;

    /// <summary>
    /// Latest live sampling diagnostic.
    /// </summary>
    public string? PerformanceSamplingError => performancePollingState.LastError;

    /// <summary>
    /// Selected cluster id.
    /// </summary>
    public string? SelectedClusterId { get; private set; }

    /// <summary>
    /// Last operation error message.
    /// </summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>
    /// Whether the page is loading initial data.
    /// </summary>
    public bool IsLoading { get; private set; }

    /// <summary>
    /// Whether an operation is in progress.
    /// </summary>
    public bool IsBusy { get; private set; }

    /// <summary>
    /// Selected cluster summary.
    /// </summary>
    public KafkaClusterSummary? SelectedCluster =>
        Clusters.FirstOrDefault(cluster => string.Equals(cluster.Config.ClusterId, SelectedClusterId, StringComparison.Ordinal));

    /// <summary>
    /// Whether the selected cluster supports direct Kafka admin operations.
    /// </summary>
    public bool CanAdminSelectedCluster => SelectedCluster is { IsReachable: true, Config.HasDirectKafkaAccess: true };

    /// <summary>Loads the default cluster configuration and available workspace evidence.</summary>
    public Task InitializeAsync(CancellationToken cancellationToken = default) => InitializeAsync(null, cancellationToken);

    /// <summary>Loads the requested cluster and the inventory used by this workspace.</summary>
    public Task InitializeAsync(string? requestedClusterId, CancellationToken cancellationToken = default) =>
        InitializeAsync(requestedClusterId, null, interactive: true, cancellationToken);

    internal async Task InitializeAsync(string? requestedClusterId, KafkaWorkbenchConfiguration? configuration,
        bool interactive, CancellationToken cancellationToken)
    {
        RequestedClusterId = requestedClusterId;
        SelectedClusterId = requestedClusterId;
        IsLoading = true;
        try
        {
            await LoadWorkspaceAsync(configuration, interactive, force: false, cancellationToken);
        }
        finally
        {
            IsLoading = false;
            HasInitialized = interactive || Workspace == KafkaWorkspace.Clusters || requestedClusterId is null;
        }
    }

    /// <summary>Reloads configuration and verifies the selected cluster before refreshing this workspace's evidence.</summary>
    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        LoadWorkspaceAsync(null, interactive: true, force: true, cancellationToken);

    private Task LoadWorkspaceAsync(KafkaWorkbenchConfiguration? configuration, bool interactive, bool force, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (configuration is null)
            {
                if (!TryRead(await ObserveEvidenceAsync(facade.GetIntegrationAsync(cancellationToken), cancellationToken), out var integration) ||
                    !TryRead(await ObserveEvidenceAsync(facade.ListClustersAsync(cancellationToken), cancellationToken), out var clusters))
                    return;
                configuration = new KafkaWorkbenchConfiguration(integration, clusters);
            }

            Integration = configuration.Integration;
            var previous = _selectedEvidence;
            Clusters = MergeClusterRuntimeState(configuration.Clusters);
            HasLoadedConfiguration = true;
            SelectedClusterId = ResolveSelectedClusterId();
            _selectedEvidence = SelectedClusterId is { } id ? Evidence.GetValueOrDefault(id) : null;
            if (previous != _selectedEvidence || SelectedCluster is null)
            {
                if (Workspace == KafkaWorkspace.Performance)
                    await performancePollingState.ActivateAsync(null, false, cancellationToken);
                ClearSelectedClusterDetails();
            }
            Dashboard = new KafkaDashboardSnapshot { Integration = Integration };
            ApplySelectedClusterToDashboard();

            if (!interactive || SelectedCluster is not { Config.HasDirectKafkaAccess: true } cluster) return;
            var verify = force && (RequestedClusterId is not null || cluster.IsReachable) ||
                         RequestedClusterId is not null && Workspace != KafkaWorkspace.Clusters && !cluster.IsReachable;
            if (verify && !await ProbeAsync(cluster.Config.ClusterId, includeInventory: Workspace == KafkaWorkspace.Clusters, cancellationToken))
                return;

            if (CanAdminSelectedCluster)
                await RefreshSelectedClusterDetailsAsync(cancellationToken);
        });

    /// <summary>Selects an exact configured cluster and loads the current workspace.</summary>
    public Task SelectClusterAsync(string clusterId, CancellationToken cancellationToken = default) =>
        InitializeAsync(clusterId, cancellationToken);

    internal string? ClusterWriteWarning { get; private set; }

    /// <summary>Reads a fresh redacted draft and revision for the form or delete confirmation.</summary>
    public async Task<KafkaClusterDraft?> OpenClusterEditorAsync(string? id, CancellationToken cancellationToken = default)
    {
        KafkaClusterDraft? draft = null;
        var success = await RunAsync(async () =>
            TryRead(await ObserveEvidenceAsync(facade.OpenClusterEditorAsync(id, cancellationToken), cancellationToken), out draft));
        return success ? draft : null;
    }

    /// <summary>Commits the form against the revision loaded when it was opened.</summary>
    public Task<bool> UpsertClusterAsync(KafkaClusterUpsertRequest request, CancellationToken cancellationToken = default) =>
        CommitClusterAsync(request.Cluster.ClusterId, false, () => facade.UpsertClusterAsync(request, cancellationToken), cancellationToken);

    /// <summary>Deletes only the cluster revision that the operator confirmed.</summary>
    public Task<bool> DeleteClusterAsync(string clusterId, OptionsRevision revision, CancellationToken cancellationToken = default) =>
        CommitClusterAsync(clusterId, true, () => facade.DeleteClusterAsync(clusterId, revision, cancellationToken), cancellationToken);

    private Task<bool> CommitClusterAsync(string clusterId, bool delete, Func<Task<Result<OptionsWriteResult>>> write,
        CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            ClusterWriteWarning = null;
            var result = await ObserveEvidenceAsync(write(), cancellationToken);
            if (!TryRead(result, out var outcome))
            {
                if (result.Status == ResultStatus.Conflict) ErrorMessage = localizer["Clusters:Messages:Changed"];
                return false;
            }

            if (delete && string.Equals(SelectedClusterId, clusterId, StringComparison.Ordinal))
            {
                // Keep the deleted exact identity visible until the user deliberately chooses another.
                RequestedClusterId = clusterId;
                ClearSelectedClusterDetails();
            }

            Evidence.TryRemove(clusterId, out _);
            await LoadWorkspaceAsync(null, interactive: true, force: false, cancellationToken);
            if (outcome.Impact is ConfigurationChangeImpact.RestartRequired or ConfigurationChangeImpact.NeedsReview
                || outcome.Warnings.Count > 0 || ErrorMessage is not null)
                ClusterWriteWarning = localizer["Clusters:Messages:ReviewSave"];
            return true;
        });

    /// <summary>
    /// Tests the selected cluster.
    /// </summary>
    public Task<bool> TestClusterAsync(string clusterId, CancellationToken cancellationToken = default) =>
        TestClusterAsync(clusterId, activate: true, cancellationToken);

    internal Task<bool> TestClusterAsync(string clusterId, bool activate, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (!await ProbeAsync(clusterId, includeInventory: true, cancellationToken)) return false;
            if (activate)
            {
                RequestedClusterId = clusterId;
                if (SelectedClusterId != clusterId)
                {
                    ClearSelectedClusterDetails();
                    SelectedClusterId = clusterId;
                    _selectedEvidence = Evidence[clusterId];
                    ApplySelectedClusterToDashboard();
                }
            }
            if (SelectedClusterId == clusterId)
                await RefreshSelectedClusterDetailsAsync(cancellationToken);
            return true;
        });

    private async Task<bool> ProbeAsync(string clusterId, bool includeInventory, CancellationToken cancellationToken)
    {
        if (Workspace == KafkaWorkspace.Performance && clusterId == SelectedClusterId)
            await performancePollingState.ActivateAsync(null, false, cancellationToken);
        var operation = includeInventory
            ? facade.TestClusterAsync(clusterId, cancellationToken)
            : facade.ProbeBrokersAsync(clusterId, cancellationToken);
        if (!TryRead(await ObserveEvidenceAsync(operation, cancellationToken), out var summary)) return false;

        ApplyClusterSummary(summary);
        if (summary.IsReachable) return true;
        ClearSelectedClusterDetailsIfSelected(clusterId);
        ErrorMessage = summary.ErrorMessage ?? localizer["Clusters:Messages:Unreachable", summary.Config.DisplayName];
        return false;
    }

    /// <summary>
    /// Creates a topic in the selected cluster.
    /// </summary>
    public async Task<bool> CreateTopicAsync(KafkaTopicCreateRequest request, CancellationToken cancellationToken = default)
    {
        var clusterId = request.ClusterId;
        return await RunAsync(async () =>
        {
            if (!TryRead(await ObserveEvidenceAsync(facade.CreateTopicAsync(request, cancellationToken), cancellationToken)))
            {
                return false;
            }

            await RefreshTopicsIfSelectedAsync(clusterId, cancellationToken);
            return true;
        });
    }

    /// <summary>
    /// Deletes a topic from the selected cluster.
    /// </summary>
    public Task<bool> DeleteTopicAsync(string topicName, CancellationToken cancellationToken = default) =>
        SelectedClusterId is { } clusterId
            ? DeleteTopicAsync(clusterId, topicName, cancellationToken)
            : Task.FromResult<bool>(false);

    /// <summary>Deletes the exact topic in a frozen cluster and reloads rows only if that cluster remains selected.</summary>
    /// <param name="clusterId">Exact cluster identity frozen before confirmation.</param>
    /// <param name="topicName">Exact topic name frozen before confirmation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<bool> DeleteTopicAsync(string clusterId, string topicName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        return await RunAsync(async () =>
        {
            if (!TryRead(await ObserveEvidenceAsync(facade.DeleteTopicAsync(clusterId, topicName, cancellationToken), cancellationToken)))
            {
                return false;
            }

            await RefreshTopicsIfSelectedAsync(clusterId, cancellationToken);
            return true;
        });
    }

    /// <summary>
    /// Clears all retained records from every partition of a selected topic without deleting it.
    /// </summary>
    public Task<bool> ClearTopicMessagesAsync(
        string topicName,
        CancellationToken cancellationToken = default) =>
        SelectedClusterId is { } clusterId
            ? ClearTopicMessagesAsync(clusterId, topicName, cancellationToken)
            : Task.FromResult<bool>(false);

    /// <summary>Clears retained records in a frozen cluster without deleting or recreating the topic.</summary>
    /// <param name="clusterId">Exact cluster identity frozen before confirmation.</param>
    /// <param name="topicName">Exact topic name frozen before confirmation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<bool> ClearTopicMessagesAsync(
        string clusterId,
        string topicName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        return await RunAsync(async () =>
        {
            if (!TryRead(await ObserveEvidenceAsync(facade.ClearTopicMessagesAsync(clusterId, topicName, cancellationToken), cancellationToken)))
            {
                return false;
            }

            await RefreshTopicsIfSelectedAsync(clusterId, cancellationToken);
            return true;
        });
    }

    /// <summary>
    /// Increases a topic partition count.
    /// </summary>
    public Task<bool> IncreasePartitionsAsync(string topicName, int increaseTo, CancellationToken cancellationToken = default) =>
        SelectedClusterId is { } clusterId
            ? IncreasePartitionsAsync(clusterId, topicName, increaseTo, cancellationToken)
            : Task.FromResult<bool>(false);

    /// <summary>Increases the partition count for a frozen cluster and topic.</summary>
    /// <param name="clusterId">Exact target cluster identity.</param>
    /// <param name="topicName">Exact target topic name.</param>
    /// <param name="increaseTo">Requested final partition count; the backend rejects reductions.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<bool> IncreasePartitionsAsync(string clusterId, string topicName, int increaseTo, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        return await RunAsync(async () =>
        {
            var request = new KafkaTopicPartitionRequest
            {
                ClusterId = clusterId,
                TopicName = topicName,
                IncreaseTo = increaseTo
            };

            if (!TryRead(await ObserveEvidenceAsync(facade.IncreasePartitionsAsync(request, cancellationToken), cancellationToken)))
            {
                return false;
            }

            await RefreshTopicsIfSelectedAsync(clusterId, cancellationToken);
            return true;
        });
    }

    /// <summary>
    /// Updates topic retention.
    /// </summary>
    public Task<bool> UpdateRetentionAsync(string topicName, long retentionMs, CancellationToken cancellationToken = default) =>
        SelectedClusterId is { } clusterId
            ? UpdateRetentionAsync(clusterId, topicName, retentionMs, cancellationToken)
            : Task.FromResult<bool>(false);

    /// <summary>Changes retention for a frozen cluster and topic.</summary>
    /// <param name="clusterId">Exact target cluster identity.</param>
    /// <param name="topicName">Exact target topic name.</param>
    /// <param name="retentionMs">Retention in milliseconds; negative one uses Kafka's unlimited convention.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<bool> UpdateRetentionAsync(string clusterId, string topicName, long retentionMs, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        return await RunAsync(async () =>
        {
            var request = new KafkaTopicRetentionRequest
            {
                ClusterId = clusterId,
                TopicName = topicName,
                RetentionMs = retentionMs
            };

            if (!TryRead(await ObserveEvidenceAsync(facade.UpdateRetentionAsync(request, cancellationToken), cancellationToken)))
            {
                return false;
            }

            await RefreshTopicsIfSelectedAsync(clusterId, cancellationToken);
            return true;
        });
    }

    /// <summary>
    /// Reads a bounded sample of recent messages from a selected cluster topic.
    /// </summary>
    public Task<KafkaTopicMessageBatch?> ReadTopicMessagesAsync(
        string topicName,
        int maxMessages,
        CancellationToken cancellationToken = default) =>
        SelectedClusterId is { } clusterId
            ? ReadTopicMessagesAsync(clusterId, topicName, maxMessages, cancellationToken)
            : Task.FromResult<KafkaTopicMessageBatch?>(null);

    /// <summary>Reads bounded recent records for a frozen cluster and topic without advancing group commits.</summary>
    /// <param name="clusterId">Exact target cluster identity.</param>
    /// <param name="topicName">Exact target topic name.</param>
    /// <param name="maxMessages">Requested sample bound, limited by the configured backend preview policy.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<KafkaTopicMessageBatch?> ReadTopicMessagesAsync(
        string clusterId,
        string topicName,
        int maxMessages,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        KafkaTopicMessageBatch? batch = null;
        await RunAsync(async () =>
        {
            var request = new KafkaTopicMessagesRequest
            {
                ClusterId = clusterId,
                TopicName = topicName,
                MaxMessages = maxMessages
            };

            if (TryRead(await ObserveEvidenceAsync(facade.ReadTopicMessagesAsync(request, cancellationToken), cancellationToken), out var loadedBatch))
            {
                batch = loadedBatch;
            }
        });

        return batch;
    }

    /// <summary>
    /// Gets partition-level retained-message inventory for a selected cluster topic.
    /// </summary>
    public Task<KafkaTopicBacklogSnapshot?> GetTopicBacklogAsync(
        string topicName,
        CancellationToken cancellationToken = default) =>
        SelectedClusterId is { } clusterId
            ? GetTopicBacklogAsync(clusterId, topicName, cancellationToken)
            : Task.FromResult<KafkaTopicBacklogSnapshot?>(null);

    /// <summary>Loads partition watermark inventory for a frozen cluster and topic.</summary>
    /// <param name="clusterId">Exact target cluster identity.</param>
    /// <param name="topicName">Exact target topic name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<KafkaTopicBacklogSnapshot?> GetTopicBacklogAsync(
        string clusterId,
        string topicName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        KafkaTopicBacklogSnapshot? snapshot = null;
        await RunAsync(async () =>
        {
            if (TryRead(await ObserveEvidenceAsync(facade.GetTopicBacklogAsync(clusterId, topicName, cancellationToken), cancellationToken), out var loadedSnapshot))
            {
                snapshot = loadedSnapshot;
            }
        });

        return snapshot;
    }

    /// <summary>
    /// Captures and stores a fresh performance snapshot.
    /// </summary>
    public async Task<bool> CapturePerformanceAsync(CancellationToken cancellationToken = default)
    {
        if (!CanAdminSelectedCluster || SelectedClusterId is not { } clusterId) return false;
        return await RunAsync(async () =>
        {
            if (!performancePollingState.IsActiveFor(clusterId))
                return await CaptureSnapshotAsync(clusterId, cancellationToken);
            if (!await performancePollingState.CaptureNowAsync(cancellationToken))
            {
                ErrorMessage = performancePollingState.LastError;
                return false;
            }

            Dashboard.LatestPerformance = performancePollingState.LatestSnapshot;
            return true;
        });
    }

    /// <summary>
    /// Enables or disables live performance sampling for the selected cluster.
    /// </summary>
    public Task SetPerformanceAutoRefreshAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        return performancePollingState.SetAutomaticRefreshAsync(enabled, cancellationToken);
    }

    /// <summary>
    /// Changes the live performance sampling interval for the current page session.
    /// </summary>
    public Task SetPerformanceRefreshIntervalAsync(
        int seconds,
        CancellationToken cancellationToken = default)
    {
        return performancePollingState.SetRefreshIntervalAsync(seconds, cancellationToken);
    }

    /// <summary>
    /// Stops live sampling when the page is no longer active.
    /// </summary>
    public Task DeactivateAsync()
    {
        return performancePollingState.DeactivateAsync();
    }

    private async Task RefreshSelectedClusterDetailsAsync(CancellationToken cancellationToken)
    {
        if (Workspace == KafkaWorkspace.Clusters) return;
        if (Workspace is KafkaWorkspace.Topics or KafkaWorkspace.Overview)
        {
            if (_selectedEvidence?.Topics is { } inventory)
                ApplyTopics(inventory.Rows);
            else
                await RefreshTopicsAsync(cancellationToken);
        }
        if (Workspace is KafkaWorkspace.ConsumerGroups or KafkaWorkspace.Overview)
        {
            if (_selectedEvidence?.Groups is { } groups)
                ApplyGroups(groups);
            else
                await RefreshConsumerGroupsAsync(cancellationToken);
        }
        EvidenceRevision++;
    }

    // Called after the primary inventory has rendered. Only the performance page owns a periodic sampler.
    internal async Task LoadSupplementalEvidenceAsync(CancellationToken cancellationToken)
    {
        if (Workspace == KafkaWorkspace.Clusters || !CanAdminSelectedCluster || SelectedClusterId is not { } clusterId || _selectedEvidence is not { } evidence) return;
        var revision = EvidenceRevision;
        await RefreshPerformanceAsync(cancellationToken);
        if (_selectedEvidence != evidence || revision != EvidenceRevision) return;
        if (Workspace == KafkaWorkspace.Performance)
        {
            if (evidence.Topics is { } existing)
                ApplyTopics(existing.Rows);
            else
                await RefreshTopicsAsync(cancellationToken);
            if (_selectedEvidence != evidence || revision != EvidenceRevision) return;
            await performancePollingState.ActivateAsync(clusterId, canSample: true, cancellationToken);
            return;
        }
        if (Workspace == KafkaWorkspace.Topics && evidence.Topics is { HasQueriedBacklogs: false } inventory)
        {
            var result = await ObserveEvidenceAsync(facade.EnrichTopicBacklogsAsync(clusterId, inventory.Rows, cancellationToken), cancellationToken);
            if (_selectedEvidence != evidence || evidence.Topics != inventory) return;
            if (TryReadSilently(result, out var enriched))
            {
                evidence.Topics = new KafkaTopicInventory(enriched.ToList(), true);
                ApplyTopics(evidence.Topics.Rows);
            }
            else TopicsError = result.Message;
        }
        if ((Workspace is KafkaWorkspace.ConsumerGroups or KafkaWorkspace.Overview) && IsPerformanceAutoRefreshEnabled &&
            (LatestPerformance is null || DateTimeOffset.UtcNow - LatestPerformance.CapturedAt > KafkaClusterEvidence.Lifetime))
        {
            await CaptureSnapshotAsync(clusterId, cancellationToken);
        }
    }

    private async Task<bool> CaptureSnapshotAsync(string clusterId, CancellationToken cancellationToken)
    {
        var evidence = _selectedEvidence;
        var revision = EvidenceRevision;
        var result = await ObserveEvidenceAsync(facade.CapturePerformanceAsync(clusterId, cancellationToken), cancellationToken);
        if (evidence != _selectedEvidence || revision != EvidenceRevision) return false;
        if (!TryRead(result, out var snapshot))
        {
            LatestPerformanceError = result.Message;
            return false;
        }

        performancePollingState.SetSnapshot(snapshot);
        LatestPerformanceError = snapshot.Message;
        return snapshot.HasMetadataSnapshot;
    }

    private void ClearSelectedClusterDetailsIfSelected(string clusterId)
    {
        if (string.Equals(SelectedClusterId, clusterId, StringComparison.Ordinal))
        {
            ClearSelectedClusterDetails();
        }
    }

    private void ClearSelectedClusterDetails()
    {
        HasDashboardSnapshot = false;
        Topics = [];
        ConsumerGroups = [];
        performancePollingState.ClearSnapshot();
        _topicsClusterId = null;
        _consumerGroupsClusterId = null;
        TopicsError = null;
        ConsumerGroupsError = null;
        LatestPerformanceError = null;
        Dashboard.TotalRetainedMessageCount = null;
        Dashboard.LatestPerformance = null;
    }

    private void ApplyClusterSummary(KafkaClusterSummary summary)
    {
        var evidence = Evidence.AddOrUpdate(summary.Config.ClusterId, _ => new KafkaClusterEvidence(summary),
            (_, previous) => previous.Probe.CapturedAt > summary.CapturedAt ? previous : new KafkaClusterEvidence(summary));
        summary = evidence.Probe;
        if (summary.Config.ClusterId == SelectedClusterId) _selectedEvidence = evidence;
        var index = Clusters.FindIndex(cluster =>
            string.Equals(cluster.Config.ClusterId, summary.Config.ClusterId, StringComparison.Ordinal));
        if (index >= 0)
        {
            Clusters[index] = summary;
        }
        else
        {
            Clusters.Add(summary);
            Clusters = Clusters
                .OrderBy(cluster => cluster.Config.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (!string.Equals(SelectedClusterId, summary.Config.ClusterId, StringComparison.Ordinal))
        {
            return;
        }

        Dashboard.SelectedCluster = summary;
        Dashboard.BrokerCount = summary.BrokerCount;
        Dashboard.TopicCount = summary.TopicCount;
        Dashboard.ConsumerGroupCount = summary.ConsumerGroupCount;
        HasDashboardSnapshot = summary.IsReachable && summary.HasTopicInventory && summary.HasConsumerGroupInventory;
    }

    private List<KafkaClusterSummary> MergeClusterRuntimeState(IReadOnlyList<KafkaClusterSummary> clusters)
    {
        var configuredIds = clusters.Select(cluster => cluster.Config.ClusterId).ToHashSet(StringComparer.Ordinal);
        foreach (var cached in Evidence)
        {
            if (!configuredIds.Contains(cached.Key)) Evidence.TryRemove(cached);
        }

        foreach (var cluster in clusters)
        {
            var id = cluster.Config.ClusterId;
            if (!Evidence.TryGetValue(id, out var evidence)) continue;
            var previous = evidence.Probe;
            if (CanPreserveRuntimeState(previous.Config, cluster.Config) &&
                DateTimeOffset.UtcNow - previous.CapturedAt <= KafkaClusterEvidence.Lifetime)
            {
                CopyRuntimeState(previous, cluster);
                if (evidence.Topics is { } topics)
                {
                    cluster.HasTopicInventory = true;
                    cluster.TopicCount = topics.Rows.Count;
                }
                if (evidence.Groups is { } groups)
                {
                    cluster.HasConsumerGroupInventory = true;
                    cluster.ConsumerGroupCount = groups.Count;
                }
            }
            else
                Evidence.TryRemove(new KeyValuePair<string, KafkaClusterEvidence>(id, evidence));
        }
        return clusters.ToList();
    }

    private void ApplySelectedClusterToDashboard()
    {
        var selectedCluster = SelectedCluster;
        if (selectedCluster is null)
        {
            return;
        }

        Dashboard.SelectedCluster = selectedCluster;
        HasDashboardSnapshot = selectedCluster.IsReachable && selectedCluster.HasTopicInventory && selectedCluster.HasConsumerGroupInventory;
        if (selectedCluster.IsReachable)
        {
            Dashboard.BrokerCount = selectedCluster.BrokerCount;
            Dashboard.TopicCount = selectedCluster.TopicCount;
            Dashboard.ConsumerGroupCount = selectedCluster.ConsumerGroupCount;
        }
    }

    private static void CopyRuntimeState(KafkaClusterSummary source, KafkaClusterSummary target)
    {
        target.IsReachable = source.IsReachable;
        target.Brokers = source.Brokers;
        target.BrokerCount = source.BrokerCount;
        target.TopicCount = source.TopicCount;
        target.ConsumerGroupCount = source.ConsumerGroupCount;
        target.HasTopicInventory = source.HasTopicInventory;
        target.HasConsumerGroupInventory = source.HasConsumerGroupInventory;
        target.CapturedAt = source.CapturedAt;
        target.ErrorMessage = source.ErrorMessage;
    }

    private static bool CanPreserveRuntimeState(KafkaClusterConfig previous, KafkaClusterConfig current)
    {
        // Credentials are redacted from summaries. A new binding invalidates their old probe evidence.
        return previous.UpdatedAt == current.UpdatedAt &&
               string.Equals(previous.BootstrapServers, current.BootstrapServers, StringComparison.Ordinal) &&
               string.Equals(previous.ClientId, current.ClientId, StringComparison.Ordinal) &&
               string.Equals(previous.SecurityProtocol, current.SecurityProtocol, StringComparison.Ordinal) &&
               string.Equals(previous.SaslMechanism, current.SaslMechanism, StringComparison.Ordinal) &&
               string.Equals(previous.SslCaLocation, current.SslCaLocation, StringComparison.Ordinal) &&
               previous.CredentialsManagedExternally == current.CredentialsManagedExternally;
    }

    private async Task RefreshTopicsAsync(CancellationToken cancellationToken)
    {
        TopicsError = null;
        if (SelectedClusterId is null)
        {
            Topics = [];
            _topicsClusterId = null;
            return;
        }

        var clusterId = SelectedClusterId;
        var evidence = _selectedEvidence;
        var result = await ObserveEvidenceAsync(facade.ListTopicDefinitionsAsync(clusterId, cancellationToken), cancellationToken);
        if (clusterId != SelectedClusterId || evidence != _selectedEvidence) return;
        if (result.IsFailure()) TopicsError = result.Message;
        if (TryRead(result, out var topics))
        {
            ApplyTopics(topics.ToList());
            if (evidence is not null) evidence.Topics = new KafkaTopicInventory(Topics, false);
        }
    }

    private void ApplyTopics(List<KafkaTopicSummary> topics)
    {
        Topics = topics;
        _topicsClusterId = SelectedClusterId;
        if (SelectedCluster is { } cluster)
        {
            cluster.HasTopicInventory = true;
            cluster.TopicCount = topics.Count;
            HasDashboardSnapshot = cluster.HasConsumerGroupInventory;
        }
        var applicationTopics = Topics
            .Where(topic => !topic.IsInternal)
            .ToList();
        Dashboard.TopicCount = Topics.Count;
        Dashboard.TotalRetainedMessageCount = applicationTopics.Count == 0
            ? 0
            : applicationTopics.All(topic => topic.RetainedMessageCount.HasValue)
                ? applicationTopics.Sum(topic => topic.RetainedMessageCount.GetValueOrDefault())
                : null;
    }

    private async Task RefreshConsumerGroupsAsync(CancellationToken cancellationToken)
    {
        ConsumerGroupsError = null;
        if (SelectedClusterId is null)
        {
            ConsumerGroups = [];
            _consumerGroupsClusterId = null;
            return;
        }

        var clusterId = SelectedClusterId;
        var evidence = _selectedEvidence;
        var result = await ObserveEvidenceAsync(facade.ListConsumerGroupsAsync(clusterId, cancellationToken), cancellationToken);
        if (clusterId != SelectedClusterId || evidence != _selectedEvidence) return;
        if (result.IsFailure()) ConsumerGroupsError = result.Message;
        if (TryRead(result, out var groups))
        {
            ApplyGroups(groups.ToList());
            if (evidence is not null) evidence.Groups = ConsumerGroups;
        }
    }

    private void ApplyGroups(List<KafkaConsumerGroupSummary> groups)
    {
        ConsumerGroups = groups;
        _consumerGroupsClusterId = SelectedClusterId;
        Dashboard.ConsumerGroupCount = groups.Count;
        if (SelectedCluster is { } cluster)
        {
            cluster.HasConsumerGroupInventory = true;
            cluster.ConsumerGroupCount = groups.Count;
            HasDashboardSnapshot = cluster.HasTopicInventory;
        }
    }

    private async Task RefreshPerformanceAsync(CancellationToken cancellationToken)
    {
        LatestPerformanceError = null;
        if (SelectedClusterId is null)
        {
            performancePollingState.ClearSnapshot();
            return;
        }

        var clusterId = SelectedClusterId;
        var evidence = _selectedEvidence;
        var revision = EvidenceRevision;
        var result = await ObserveEvidenceAsync(facade.GetLatestPerformanceAsync(clusterId, cancellationToken), cancellationToken);
        if (_selectedEvidence != evidence || revision != EvidenceRevision) return;
        if (!string.Equals(clusterId, SelectedClusterId, StringComparison.Ordinal)) return;
        if (result.IsFailure())
        {
            LatestPerformanceError = result.Message;
            ErrorMessage = result.Message;
            return;
        }

        var snapshot = result.Data;
        if (snapshot is not null && SelectedCluster is { } selected && snapshot.CapturedAt < selected.Config.UpdatedAt)
            snapshot = null;
        performancePollingState.SetSnapshot(snapshot);
        Dashboard.LatestPerformance = snapshot;
    }

    private async Task RefreshTopicsIfSelectedAsync(string clusterId, CancellationToken cancellationToken)
    {
        if (Evidence.TryGetValue(clusterId, out var evidence)) evidence.Topics = null;
        if (clusterId != SelectedClusterId) return;
        await RefreshTopicsAsync(cancellationToken);
        EvidenceRevision++;
    }

    private string? ResolveSelectedClusterId()
    {
        if (RequestedClusterId is not null) return RequestedClusterId;
        var selectedCluster = string.IsNullOrWhiteSpace(SelectedClusterId)
            ? null
            : Clusters.FirstOrDefault(cluster => string.Equals(cluster.Config.ClusterId, SelectedClusterId, StringComparison.Ordinal));
        if (selectedCluster?.IsReachable == true)
        {
            return selectedCluster.Config.ClusterId;
        }

        var connectedCluster = Clusters.FirstOrDefault(cluster => cluster.IsReachable);
        if (connectedCluster is not null)
        {
            return connectedCluster.Config.ClusterId;
        }

        if (selectedCluster is not null)
        {
            return selectedCluster.Config.ClusterId;
        }

        if (!string.IsNullOrWhiteSpace(Integration.PrimaryClusterId) &&
            Clusters.Any(cluster => string.Equals(cluster.Config.ClusterId, Integration.PrimaryClusterId, StringComparison.Ordinal)))
        {
            return Integration.PrimaryClusterId;
        }

        return Clusters.FirstOrDefault()?.Config.ClusterId;
    }

    private async Task RunAsync(Func<Task> action)
    {
        IsBusy = ++_busyOperations > 0;
        ErrorMessage = null;
        try
        {
            await action();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            ErrorMessage = localizer["Page:Messages:OperationFailed"].Value;
        }
        finally
        {
            IsBusy = --_busyOperations > 0;
        }
    }

    private async Task<bool> RunAsync(Func<Task<bool>> action)
    {
        IsBusy = ++_busyOperations > 0;
        ErrorMessage = null;
        try
        {
            return await action();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            ErrorMessage = localizer["Page:Messages:OperationFailed"].Value;
            return false;
        }
        finally
        {
            IsBusy = --_busyOperations > 0;
        }
    }

    private bool TryRead(Result result)
    {
        if (result.IsSuccess())
        {
            return true;
        }

        ErrorMessage = result.Message;
        return false;
    }

    private static async Task<T> ObserveEvidenceAsync<T>(Task<T> operation, CancellationToken cancellationToken)
    {
        var result = await operation;
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private bool TryRead<T>(Result<T> result, [NotNullWhen(true)] out T? data) where T : class
    {
        data = result.Data;
        if (result.IsSuccess() && data is not null) return true;

        ErrorMessage = result.Message;
        return false;
    }

    private static bool TryReadSilently<T>(Result<T> result, [NotNullWhen(true)] out T? data) where T : class
    {
        data = result.Data;
        return result.IsSuccess() && data is not null;
    }
}
