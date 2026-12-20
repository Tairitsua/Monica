using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Configuration;
using Monica.EventBus.Kafka.Abstractions;
using Monica.EventBus.Kafka.Models;
using Microsoft.Extensions.Options;
using Monica.Core.Extensions;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Services;

/// <summary>
/// Coordinates configured Kafka clusters and direct broker probes.
/// </summary>
public sealed class KafkaClusterService(
    IKafkaAdminProvider adminProvider,
    KafkaBootstrapEndpointProbe bootstrapEndpointProbe,
    IOptions<ModuleKafkaManagementOption> options,
    IServiceProvider? services = null, IKafkaClusterConfigProvider? runtime = null)
{
    internal KafkaClusterConfig? RuntimeCluster => runtime?.GetCluster();

    private readonly Func<KafkaClusterConfig, CancellationToken, Task<KafkaBootstrapEndpointProbeResult>> _probeBootstrap
        = bootstrapEndpointProbe.ProbeAsync;

    internal KafkaClusterService(IKafkaAdminProvider adminProvider,
        IOptions<ModuleKafkaManagementOption> options,
        Func<KafkaClusterConfig, CancellationToken, Task<KafkaBootstrapEndpointProbeResult>> probeBootstrap, IKafkaClusterConfigProvider? runtime = null)
        : this(adminProvider, new KafkaBootstrapEndpointProbe(options), options, runtime: runtime)
    {
        ArgumentNullException.ThrowIfNull(probeBootstrap);
        _probeBootstrap = probeBootstrap;
    }

    /// <summary>Gets presentation summaries with SASL credentials removed.</summary>
    public async Task<IReadOnlyList<KafkaClusterSummary>> ListClustersAsync(CancellationToken cancellationToken = default)
    {
        var clusters = GetEffectiveEntries(cancellationToken);
        var summaries = new List<KafkaClusterSummary>(clusters.Count);

        foreach (var cluster in clusters)
        {
            summaries.Add(await BuildSummaryAsync(cluster, refreshBrokerMetadata: false, cancellationToken));
        }

        return summaries;
    }

    /// <summary>Resolves private server-side broker configuration, including credentials.</summary>
    /// <remarks>Use presentation summaries when returning cluster information to a UI or HTTP caller.</remarks>
    public Task<KafkaClusterConfig> GetRequiredClusterAsync(string clusterId, CancellationToken cancellationToken = default) =>
        Task.FromResult(GetRequiredEntry(clusterId, cancellationToken).Config);

    private ClusterEntry GetRequiredEntry(string clusterId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);

        var clusters = GetEffectiveEntries(cancellationToken);
        return clusters.FirstOrDefault(cluster => string.Equals(cluster.Config.ClusterId, clusterId, StringComparison.Ordinal))
               ?? throw new KeyNotFoundException($"Kafka cluster '{clusterId}' was not found.");
    }

    /// <summary>
    /// Gets a cluster that can be used for direct Kafka administration after a managed endpoint preflight.
    /// </summary>
    /// <param name="clusterId">Cluster identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reachable direct Kafka cluster configuration.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the cluster does not expose direct Kafka access or none of its bootstrap endpoints is reachable.
    /// </exception>
    public async Task<KafkaClusterConfig> GetRequiredDirectAdminClusterAsync(
        string clusterId,
        CancellationToken cancellationToken = default)
    {
        var cluster = await GetRequiredClusterAsync(clusterId, cancellationToken);
        await EnsureDirectKafkaAccessAsync(cluster, cancellationToken);
        return cluster;
    }

    /// <summary>
    /// Verifies that a cluster exposes direct Kafka access and at least one bootstrap endpoint accepts TCP connections.
    /// </summary>
    /// <param name="cluster">Cluster configuration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when direct Kafka access is unavailable or endpoint preflight fails.
    /// </exception>
    public async Task EnsureDirectKafkaAccessAsync(
        KafkaClusterConfig cluster,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cluster);

        if (!cluster.HasDirectKafkaAccess)
        {
            throw new InvalidOperationException(
                $"Kafka cluster '{cluster.ClusterId}' is visible but direct admin access is not configured.");
        }

        var preflight = await _probeBootstrap(cluster, cancellationToken);
        if (!preflight.IsReachable)
        {
            throw new InvalidOperationException(
                preflight.ErrorMessage ?? $"Kafka cluster '{cluster.ClusterId}' is not reachable.");
        }
    }

    private IManagedKafkaClusters? Managed => services?.GetService<IManagedKafkaClusters>();

    private IManagedKafkaClusters Editor(string? id)
    {
        if (id is not null && (string.Equals(RuntimeCluster?.Clone().Normalize().ClusterId, id, StringComparison.OrdinalIgnoreCase) ||
            HostClusters().Any(cluster => string.Equals(cluster.Clone().Normalize().ClusterId, id, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("This Kafka cluster belongs to the host and cannot be edited.");
        return Managed ?? throw new InvalidOperationException("Editing Kafka clusters is disabled.");
    }

    internal Task<KafkaClusterDraft> OpenAsync(string? id, CancellationToken ct) => Editor(id).OpenAsync(id, ct);

    internal Task<OptionsWriteResult> SaveAsync(KafkaClusterUpsertRequest request, CancellationToken ct)
    {
        var cluster = request.Cluster.Clone().Normalize();
        return Editor(cluster.ClusterId).SaveAsync(request with { Cluster = cluster }, ct);
    }

    internal Task<OptionsWriteResult> DeleteAsync(string id, OptionsRevision revision, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Editor(id.Trim()).DeleteAsync(id.Trim(), revision, ct);
    }

    public Task<KafkaClusterSummary> TestConnectionAsync(string clusterId, CancellationToken cancellationToken = default) =>
        TestConnectionAsync(clusterId, includeInventory: true, cancellationToken);

    internal async Task<KafkaClusterSummary> TestConnectionAsync(string clusterId, bool includeInventory, CancellationToken cancellationToken)
    {
        var cluster = GetRequiredEntry(clusterId, cancellationToken);
        var summary = await BuildSummaryAsync(cluster, refreshBrokerMetadata: true, cancellationToken, includeInventory);
        if (!summary.IsReachable)
        {
            summary.ErrorMessage ??= $"Kafka cluster '{cluster.Config.ClusterId}' is not reachable.";
        }

        return summary;
    }

    /// <summary>Gets the effective cluster configurations in display-name order.</summary>
    /// <remarks>These server-side records can contain credentials. Use <see cref="ListClustersAsync"/> for presentation.</remarks>
    public Task<IReadOnlyList<KafkaClusterConfig>> GetEffectiveClustersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<KafkaClusterConfig>>(GetEffectiveEntries(cancellationToken).Select(entry => entry.Config).ToList());

    private sealed record ClusterEntry(KafkaClusterConfig Config, KafkaClusterOwnership Ownership);

    private IEnumerable<KafkaClusterConfig> HostClusters()
    {
        var configuration = options.Value;
        return services is not null && configuration.ResolveConfiguredClusters is { } resolve
            ? configuration.ConfiguredClusters.Concat(resolve(services))
            : configuration.ConfiguredClusters;
    }

    private IReadOnlyList<ClusterEntry> GetEffectiveEntries(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clusters = new Dictionary<string, ClusterEntry>(StringComparer.OrdinalIgnoreCase);
        // An external provider can change independently. Host connections always reserve their IDs.
        if (RuntimeCluster is { } transport) Add(transport, KafkaClusterOwnership.RuntimeOwned);
        foreach (var configured in HostClusters()) Add(configured, KafkaClusterOwnership.ModuleConfig);
        if (Managed is { } managed)
            foreach (var connection in managed.GetConnections()) Add(connection, KafkaClusterOwnership.Managed);

        return clusters.Values.OrderBy(entry => entry.Config.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

        void Add(KafkaClusterConfig cluster, KafkaClusterOwnership ownership)
        {
            var normalized = cluster.Clone().Normalize();
            clusters.TryAdd(normalized.ClusterId, new ClusterEntry(normalized, ownership));
        }
    }

    private async Task<KafkaClusterSummary> BuildSummaryAsync(
        ClusterEntry entry,
        bool refreshBrokerMetadata,
        CancellationToken cancellationToken,
        bool includeInventory = false)
    {
        var cluster = entry.Config;
        var summary = new KafkaClusterSummary
        {
            Config = CreateSummaryConfiguration(cluster),
            Ownership = entry.Ownership,
            HasEventBus = entry.Ownership == KafkaClusterOwnership.RuntimeOwned,
            CapturedAt = DateTimeOffset.UtcNow
        };

        if (!summary.Config.HasDirectKafkaAccess)
        {
            summary.ErrorMessage = summary.Config.CredentialsManagedExternally
                ? "Kafka broker credentials are managed outside Monica; direct admin operations are disabled."
                : "Kafka bootstrap servers or credentials are not available for direct admin operations.";
            return summary;
        }

        if (!refreshBrokerMetadata)
        {
            return summary;
        }

        var preflight = await _probeBootstrap(cluster, cancellationToken);
        if (!preflight.IsReachable)
        {
            summary.IsReachable = false;
            summary.ErrorMessage = preflight.ErrorMessage;
            return summary;
        }

        try
        {
            var connection = await adminProvider.TestConnectionAsync(cluster, cancellationToken);
            summary.IsReachable = true;
            summary.Brokers = connection.Brokers;
            summary.BrokerCount = connection.Brokers.Count;
            if (includeInventory) await TryPopulateInventoryCountsAsync(summary, cluster, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            summary.IsReachable = false;
            summary.ErrorMessage = BuildConnectionErrorMessage(ex);
        }

        return summary;
    }

    private async Task TryPopulateInventoryCountsAsync(
        KafkaClusterSummary summary,
        KafkaClusterConfig cluster,
        CancellationToken cancellationToken)
    {
        try
        {
            var topics = await adminProvider.ListTopicMetadataAsync(cluster, cancellationToken);
            summary.TopicCount = topics.Count;
            summary.HasTopicInventory = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            summary.ErrorMessage = $"Kafka connection succeeded, but topic metadata could not be read: {ex.GetMessageRecursively()}";
        }

        try
        {
            var groups = await adminProvider.ListConsumerGroupsAsync(cluster, cancellationToken);
            summary.ConsumerGroupCount = groups.Count;
            summary.HasConsumerGroupInventory = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var groupError = $"consumer group metadata could not be read: {ex.GetMessageRecursively()}";
            summary.ErrorMessage = string.IsNullOrWhiteSpace(summary.ErrorMessage)
                ? $"Kafka connection succeeded, but {groupError}"
                : $"{summary.ErrorMessage}; {groupError}";
        }
    }

    private static string BuildConnectionErrorMessage(Exception exception)
    {
        var message = exception.GetMessageRecursively();
        if (message.Contains("Local: Broker transport failure", StringComparison.OrdinalIgnoreCase))
        {
            return $"{message}. TCP reached the bootstrap endpoint, but Kafka metadata could not be read. " +
                   "Check the broker advertised.listeners value, security protocol, SASL/SSL settings, and whether the advertised broker address is reachable from Monica.";
        }

        return message;
    }

    private static KafkaClusterConfig CreateSummaryConfiguration(KafkaClusterConfig cluster)
    {
        var summary = cluster.Clone().Normalize();
        summary.SaslUsername = null;
        summary.SaslPassword = null;
        return summary;
    }
}
