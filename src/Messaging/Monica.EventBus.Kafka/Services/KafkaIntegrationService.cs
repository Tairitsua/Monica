using Microsoft.Extensions.Options;
using Monica.EventBus.Kafka.Models;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Services;

/// <summary>
/// Builds Kafka integration status snapshots for native Kafka and management-only clusters.
/// </summary>
public sealed class KafkaIntegrationService(
    KafkaClusterService clusterService,
    IOptions<ModuleKafkaManagementOption> options,
    KafkaRuntimeBindings? runtimeBindings = null)
{
    public async Task<KafkaIntegrationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var clusters = await clusterService.GetEffectiveClustersAsync(cancellationToken);
        var runtime = clusterService.RuntimeCluster;
        var bindings = (runtimeBindings?.Capture() ?? []).Select(binding => new KafkaHostBinding(
            ResolveBinding(binding, clusters), binding.Topic, binding.GroupId, binding.ChannelId))
            .Distinct().OrderBy(binding => binding.ChannelId, StringComparer.Ordinal)
            .ThenBy(binding => binding.Topic, StringComparer.Ordinal).ThenBy(binding => binding.GroupId, StringComparer.Ordinal).ToArray();
        var primaryCluster = ResolvePrimaryCluster(clusters, runtime, bindings);
        var hasChannels = bindings.Any(binding => binding.ChannelId is not null);
        var mode = runtime is not null
            ? hasChannels ? KafkaIntegrationMode.EventBusAndDataChannel : KafkaIntegrationMode.DirectKafka
            : hasChannels ? KafkaIntegrationMode.DataChannel
            : primaryCluster is null ? KafkaIntegrationMode.NotConfigured : KafkaIntegrationMode.ManagementOnly;

        return new KafkaIntegrationSnapshot
        {
            Mode = mode,
            ClusterEditingEnabled = options.Value.EnableClusterEditing,
            EventBusRegistered = runtime is not null,
            Bindings = bindings,
            ActiveProviderName = runtime is null ? "Not registered" : "Kafka",
            PrimaryClusterId = primaryCluster?.ClusterId,
            Capabilities = ResolveCapabilities(mode, primaryCluster),
            Messages = BuildMessages(mode, primaryCluster)
        };
    }

    private KafkaClusterConfig? ResolvePrimaryCluster(IReadOnlyList<KafkaClusterConfig> clusters, KafkaClusterConfig? runtime,
        IReadOnlyList<KafkaHostBinding> bindings)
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

        return runtime ?? clusters.FirstOrDefault(cluster => bindings.Any(binding => binding.ClusterId == cluster.ClusterId))
            ?? clusters.FirstOrDefault();
    }

    private static string? ResolveBinding(KafkaRuntimeBinding binding, IReadOnlyList<KafkaClusterConfig> clusters)
    {
        if (!string.IsNullOrWhiteSpace(binding.ClusterId))
            return clusters.FirstOrDefault(c => c.ClusterId == binding.ClusterId)?.ClusterId;

        // Only a unique complete seed set and matching security protocol can identify an unnamed route.
        // A shared broker or a matching group name alone does not establish cluster identity.
        var endpoints = Seeds(binding.BootstrapServers);
        if (endpoints.Count == 0) return null;
        var matches = clusters.Where(c => string.Equals(c.SecurityProtocol ?? "Plaintext", binding.SecurityProtocol ?? "Plaintext",
                StringComparison.OrdinalIgnoreCase) && endpoints.SetEquals(Seeds(c.BootstrapServers))).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].ClusterId : null;
    }

    private static HashSet<string> Seeds(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static KafkaConsoleCapabilities ResolveCapabilities(KafkaIntegrationMode mode, KafkaClusterConfig? primaryCluster)
    {
        var capabilities = mode is KafkaIntegrationMode.DirectKafka or KafkaIntegrationMode.EventBusAndDataChannel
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
