using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Providers.ConfluentKafka;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Services;

/// <summary>
/// Builds Kafka integration status snapshots for native Kafka and management-only clusters.
/// </summary>
public sealed class KafkaIntegrationService(
    IServiceProvider serviceProvider,
    KafkaClusterService clusterService,
    IOptions<ModuleEventBusKafkaOption> options)
{
    public async Task<KafkaIntegrationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var clusters = await clusterService.GetEffectiveClustersAsync(cancellationToken);
        var activeProvider = serviceProvider.GetService<IEventTransport>();
        var primaryCluster = ResolvePrimaryCluster(clusters);
        var mode = ResolveMode(activeProvider, primaryCluster);

        return new KafkaIntegrationSnapshot
        {
            Mode = mode,
            ActiveProviderName = ResolveProviderName(activeProvider),
            PrimaryClusterId = primaryCluster?.ClusterId,
            Capabilities = ResolveCapabilities(mode, primaryCluster),
            Messages = BuildMessages(mode, primaryCluster)
        };
    }

    private KafkaClusterConfig? ResolvePrimaryCluster(IReadOnlyList<KafkaClusterConfig> clusters)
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

        if (option.DirectEventBusCluster is not null)
        {
            return option.DirectEventBusCluster.Clone().Normalize();
        }

        return clusters.FirstOrDefault();
    }

    private KafkaIntegrationMode ResolveMode(IEventTransport? activeProvider, KafkaClusterConfig? primaryCluster)
    {
        if (activeProvider is KafkaEventBusProvider || options.Value.DirectEventBusCluster is not null)
        {
            return KafkaIntegrationMode.DirectKafka;
        }

        return primaryCluster is null ? KafkaIntegrationMode.NotConfigured : KafkaIntegrationMode.Unknown;
    }

    private static string ResolveProviderName(IEventTransport? activeProvider)
    {
        if (activeProvider is null)
        {
            return "Not configured";
        }

        return activeProvider switch
        {
            KafkaEventBusProvider => "Kafka",
            _ => activeProvider.GetType().Name
        };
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
