using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Configuration;
using Monica.EventBus.Kafka.Configurations;
using Monica.Core.Modularity.Models;
using Monica.EventBus.Kafka.Abstractions;
using Monica.EventBus.Kafka.Facades;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Providers.ConfluentKafka;
using Monica.EventBus.Kafka.Services;
using Monica.Kafka;

namespace Monica.Modules;

public static class ModuleKafkaManagementBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers Kafka management and console services.
        /// </summary>
        /// <param name="action">Optional module option configuration.</param>
        /// <returns>The host-bound Kafka management registration.</returns>
        public ModuleRegistration<ModuleKafkaManagement, ModuleKafkaManagementOption> AddKafkaManagement(Action<ModuleKafkaManagementOption>? action = null)
        {
            return builder.AddModule<ModuleKafkaManagement, ModuleKafkaManagementOption>(action);
        }
    }
}

/// <summary>Optional Kafka management and console services.</summary>
public sealed class ModuleKafkaManagement : MonicaModule<ModuleKafkaManagementOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(KafkaPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(KafkaPermissions.View, PermissionTraits.Sensitive);
                permissions.Execute(KafkaPermissions.Probe, PermissionTraits.HostControl);
                permissions.Write(KafkaPermissions.Manage, PermissionTraits.Destructive);
            }, typeof(ModuleKafkaManagement)));
    }

    public override void ConfigureServices(ModuleContext<ModuleKafkaManagementOption> context)
    {
        var services = context.Services;
        if (context.Options.EnableClusterEditing) context.Options.RegisterEditor(context);
        services.TryAddSingleton<KafkaPerformanceCache>();
        services.TryAddSingleton<KafkaBootstrapEndpointProbe>();
        services.TryAddSingleton<KafkaRuntimeBindings>();
        services.TryAddScoped<IKafkaAdminProvider, ConfluentKafkaAdminProvider>();
        services.TryAddScoped<IKafkaMessageReader, ConfluentKafkaMessageReader>();
        services.TryAddScoped<IKafkaOffsetMetricsProvider, ConfluentKafkaOffsetMetricsProvider>();
        services.TryAddScoped<KafkaIntegrationService>();
        services.TryAddScoped<KafkaClusterService>();
        services.TryAddScoped<KafkaTopicService>();
        services.TryAddScoped<KafkaConsumerGroupService>();
        services.TryAddScoped<KafkaConsumerMetricsService>();
        services.TryAddScoped<KafkaPerformanceService>();
        services.TryAddScoped<KafkaDashboardService>();
        services.TryAddScoped<KafkaConsoleFacade>();
    }
}

/// <summary>
/// Registration extensions for additional host-owned Kafka clusters.
/// </summary>
public static class ModuleKafkaManagementRegistrationExtensions
{
    /// <summary>
    /// Declares a visible Kafka cluster without changing the active EventBus provider.
    /// </summary>
    /// <param name="module">The Kafka management registration to configure.</param>
    /// <param name="cluster">Cluster configuration.</param>
    /// <returns>The current registration.</returns>
    public static ModuleRegistration<ModuleKafkaManagement, ModuleKafkaManagementOption> AddConfiguredCluster(this ModuleRegistration<ModuleKafkaManagement, ModuleKafkaManagementOption> module, KafkaClusterConfig cluster)
    {
        var normalized = cluster.Clone().Normalize();
        module.Configure(options => options.AddOrReplaceConfiguredCluster(normalized));
        return module;
    }

}

public sealed class ModuleKafkaManagementOption : ModuleOptions<ModuleKafkaManagement>
{
    /// <summary>
    /// Enables the in-place cluster editor. Defaults to false. Requires a managed write target
    /// or an editor supplied by the host. Host-declared and transport clusters remain read-only.
    /// </summary>
    public bool EnableClusterEditing { get; set; }

    internal Action<ModuleContext<ModuleKafkaManagementOption>> RegisterEditor { get; private set; } =
        Register<OptionsKafkaClusters>;

    /// <summary>Enables editing with the host's own annotated options subtype, preserving its configuration identity.</summary>
    public void UseManagedClusters<T>() where T : OptionsKafkaClusters, new()
    {
        EnableClusterEditing = true;
        RegisterEditor = Register<T>;
    }

    private static void Register<T>(ModuleContext<ModuleKafkaManagementOption> context) where T : OptionsKafkaClusters
    {
        context.DeclareManagedSettings<T>();
        context.Services.AddScoped<IManagedKafkaClusters, ManagedKafkaClusters<T>>();
    }

    /// <summary>
    /// Gets the clusters declared through module configuration.
    /// </summary>
    /// <remarks>
    /// Connections supplied here remain read-only. The native transport and managed list are separate sources.
    /// </remarks>
    public List<KafkaClusterConfig> ConfiguredClusters { get; } = [];

    /// <summary>Resolves additional console clusters on demand. Transport ownership remains with the direct EventBus cluster.</summary>
    public Func<IServiceProvider, IEnumerable<KafkaClusterConfig>>? ResolveConfiguredClusters { get; set; }

    /// <summary>
    /// Gets or sets the primary cluster selected by integration and dashboard views.
    /// </summary>
    public string? PrimaryClusterId { get; set; }

    /// <summary>
    /// Gets or sets the default Kafka client id used when a cluster does not specify one.
    /// </summary>
    public string ClientId { get; set; } = "monica-eventbus-kafka";

    /// <summary>
    /// Gets or sets the request timeout used by Kafka admin operations.
    /// </summary>
    /// <remarks>
    /// Values below one second are normalized to one second before they reach librdkafka so a
    /// non-positive duration cannot become an unbounded native wait.
    /// </remarks>
    public TimeSpan AdminRequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets the maximum time a Kafka client spends establishing a broker connection.
    /// </summary>
    /// <remarks>
    /// The effective value is at least one second and never exceeds
    /// <see cref="AdminRequestTimeout"/>. The five-second default prevents librdkafka's longer
    /// connection-setup default from outliving console request timeouts when a broker is offline.
    /// </remarks>
    public TimeSpan ConnectionSetupTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the managed TCP timeout used before creating native Kafka clients for console probes.
    /// </summary>
    /// <remarks>
    /// The probe is a defensive preflight for user-entered bootstrap servers. When all endpoints
    /// fail this check, the console reports the cluster as unreachable without constructing a
    /// native Kafka client.
    /// </remarks>
    public TimeSpan BootstrapEndpointProbeTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets or sets the maximum number of consumer groups inspected by one console request.
    /// </summary>
    /// <remarks>
    /// This limit bounds both the group list returned to the UI and the number of temporary
    /// consumers created while collecting committed offsets for one performance snapshot.
    /// </remarks>
    public int MaxConsumerGroupsToInspect { get; set; } = 100;

    /// <summary>
    /// Gets or sets the maximum number of topic partitions included in one Kafka offset request.
    /// </summary>
    /// <remarks>
    /// Large clusters can exceed broker or client request limits when all partitions are sent in
    /// one call. Batching keeps topic inventory and live performance sampling bounded.
    /// </remarks>
    public int OffsetQueryBatchSize { get; set; } = 500;

    /// <summary>
    /// Gets or sets the maximum number of read-only consumer offset queries executed concurrently.
    /// </summary>
    /// <remarks>
    /// Each query owns one short-lived native consumer because a Kafka consumer group id is fixed
    /// when the client is built. Keep this value low to bound native memory, connections, and
    /// worker threads while sampling several groups.
    /// </remarks>
    public int ConsumerOffsetQueryParallelism { get; set; } = 2;

    /// <summary>
    /// Gets or sets the maximum number of topic configuration resources sent to one describe call.
    /// </summary>
    public int TopicConfigQueryBatchSize { get; set; } = 100;

    /// <summary>
    /// Gets or sets the maximum number of topic messages a console preview request can return.
    /// </summary>
    /// <remarks>
    /// The UI can request a smaller value, but larger values are clamped to this limit to keep
    /// diagnostic reads bounded and avoid loading too many payloads into memory.
    /// </remarks>
    public int MessagePreviewMaxMessages { get; set; } = 50;

    /// <summary>
    /// Gets or sets the maximum time spent polling Kafka for one topic message preview.
    /// </summary>
    /// <remarks>
    /// Preview reads use a temporary read-only consumer and stop when this timeout is reached even
    /// if fewer than the requested number of messages were found.
    /// </remarks>
    public TimeSpan MessagePreviewTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the maximum number of value bytes decoded for each previewed message.
    /// </summary>
    /// <remarks>
    /// Larger values are truncated before UTF-8 or base64 conversion so the console can inspect
    /// large topics without rendering unbounded payloads.
    /// </remarks>
    public int MessagePreviewMaxValueBytes { get; set; } = 64 * 1024;

    /// <summary>
    /// Adds or replaces a configured cluster using its normalized cluster id.
    /// </summary>
    /// <param name="cluster">Cluster configuration to store in the Option.</param>
    public void AddOrReplaceConfiguredCluster(KafkaClusterConfig cluster)
    {
        var normalized = cluster.Clone().Normalize();
        ConfiguredClusters.RemoveAll(existing =>
            string.Equals(existing.ClusterId, normalized.ClusterId, StringComparison.Ordinal));
        ConfiguredClusters.Add(normalized);
    }
}
