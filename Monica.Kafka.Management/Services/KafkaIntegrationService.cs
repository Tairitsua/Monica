using Microsoft.Extensions.Options;
using Monica.EventBus.Kafka.Models;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Services;

/// <summary>
/// Builds Kafka integration status snapshots for native Kafka and management-only clusters.
/// </summary>
public sealed class KafkaIntegrationService(
    KafkaClusterService clusterService,
    IOptions<ModuleKafkaManagementOption> options)
{
    public async Task<KafkaIntegrationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var clusters = await clusterService.GetEffectiveClustersAsync(cancellationToken);
        var runtime = clusterService.RuntimeCluster;
        var primaryCluster = ResolvePrimaryCluster(clusters, runtime);
        var mode = ResolveMode(runtime, primaryCluster);

        return new KafkaIntegrationSnapshot
        {
            Mode = mode,
            ActiveProviderName = runtime is null ? "Not configured" : "Kafka",
            PrimaryClusterId = primaryCluster?.ClusterId,
            Capabilities = ResolveCapabilities(mode, primaryCluster),
            Messages = BuildMessages(mode, primaryCluster)
        };
    }

    private KafkaClusterConfig? ResolvePrimaryCluster(IReadOnlyList<KafkaClusterConfig> clusters, KafkaClusterConfig? runtime)
    {
        var option = options.Value;
        if (!string.IsNullOrWhiteSpace(option.PrimaryClusterId))
        {
            var configuredPrimary = clusters.FirstOrDefault(cluster =>
                string.Equals(cluster.ClusterId, option.PrimaryClusterId, StringComparison.Ordinal));
            if (configuredPrimary is not null)
            {
                return configuredPrimary;
            }
        }

        return runtime ?? clusters.FirstOrDefault();
    }

    private static KafkaIntegrationMode ResolveMode(KafkaClusterConfig? runtime, KafkaClusterConfig? primaryCluster)
    {
        if (runtime is not null)
        {
            return KafkaIntegrationMode.DirectKafka;
        }

        return primaryCluster is null ? KafkaIntegrationMode.NotConfigured : KafkaIntegrationMode.Unknown;
    }

    private static KafkaConsoleCapabilities ResolveCapabilities(KafkaIntegrationMode mode, KafkaClusterConfig? primaryCluster)
    {
        var capabilities = mode == KafkaIntegrationMode.DirectKafka
            ? KafkaConsoleCapabilities.PublishSubscribe
            : KafkaConsoleCapabilities.None;

        if (primaryCluster?.HasDirectKafkaAccess == true)
        {
            capabilities |= KafkaConsoleCapabilities.TopicAdmin |
                            KafkaConsoleCapabilities.ConsumerGroups |
                            KafkaConsoleCapabilities.PerformanceSampling;
        }

        if (!string.IsNullOrWhiteSpace(primaryCluster?.JmxEndpoint))
        {
            capabilities |= KafkaConsoleCapabilities.JmxMetrics;
        }

        return capabilities;
    }

    private static IReadOnlyList<string> BuildMessages(KafkaIntegrationMode mode, KafkaClusterConfig? primaryCluster)
    {
        var messages = new List<string>();

        if (mode == KafkaIntegrationMode.NotConfigured)
        {
            messages.Add("No Kafka integration has been configured.");
        }

        if (primaryCluster is not null && !primaryCluster.HasDirectKafkaAccess)
        {
            messages.Add("Direct Kafka administration is unavailable because broker access is not configured in Monica.");
        }

        return messages;
    }
}
