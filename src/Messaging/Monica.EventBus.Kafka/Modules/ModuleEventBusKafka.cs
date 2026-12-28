using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Providers.ConfluentKafka;
using Monica.EventBus.Kafka.Services;
using Monica.Kafka;

namespace Monica.Modules;

public static class ModuleEventBusKafkaBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the Kafka EventBus provider.
        /// </summary>
        /// <param name="action">Optional module option configuration.</param>
        /// <returns>The host-bound Kafka EventBus registration.</returns>
        public ModuleRegistration<ModuleEventBusKafka, ModuleEventBusKafkaOption> AddEventBusKafka(Action<ModuleEventBusKafkaOption>? action = null)
        {
            return builder.AddModule<ModuleEventBusKafka, ModuleEventBusKafkaOption>(action);
        }
    }
}

public sealed class ModuleEventBusKafka : MonicaModule<ModuleEventBusKafkaOption>, IWebModule,
      IEventBusProviderModule
{
    /// <inheritdoc />
    public Type ProvidesFor => typeof(ModuleEventBus);

    /// <inheritdoc />
    public EventBusProviderKind ProviderType => EventBusProviderKind.Kafka;

    /// <inheritdoc />
    public EventBusProviderCapabilities Capabilities =>
        EventBusProviderCapabilities.BulkPublish |
        EventBusProviderCapabilities.Streaming;

    /// <inheritdoc />
    public string DisplayName => "Kafka";

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleEventBus>();
        module.Require<ModuleJsonSerialization>();
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleEventBusKafkaOption> context)
        => context.Options.ValidateConsumerSettings();
}

public static class ModuleEventBusKafkaRegistrationExtensions
{
    /// <summary>
    /// Enables the native Kafka provider as the default distributed EventBus provider.
    /// </summary>
    /// <param name="module">The Kafka EventBus registration to configure.</param>
    /// <param name="cluster">Cluster used by the native Kafka producer and subscription consumers.</param>
    /// <returns>The current registration.</returns>
    /// <remarks>
    /// This method intentionally performs the provider switch. Registering this module or the UI
    /// alone does not replace an existing EventBus provider.
    /// </remarks>
    public static ModuleRegistration<ModuleEventBusKafka, ModuleEventBusKafkaOption> UseKafkaProvider(this ModuleRegistration<ModuleEventBusKafka, ModuleEventBusKafkaOption> module, KafkaClusterConfig cluster)
    {
        var normalized = cluster.Clone().Normalize();
        normalized.CredentialsManagedExternally = false;

        module.Require<ModuleEventBus, ModuleEventBusOption>(static bus =>
            bus.UseProvider<KafkaEventBusProvider>(EventTransportLocality.CrossHost));
        module.Require<ModuleHostedService>();

        module.Configure(options =>
        {
            options.DirectEventBusCluster = normalized;
        });

        module.ConfigureServices(context =>
        {
            context.Services.TryAddSingleton<IKafkaClusterConfigProvider, KafkaClusterConfigProvider>();
            context.Services.AddSingleton<KafkaMessageRetryPolicy>();
            context.Services.AddHostedService<KafkaEventBusSubscriptionHostedService>();
        }, ModuleRegistrationOrder.Late);

        return module;
    }
}

/// <summary>
/// Configuration options for the native Kafka EventBus transport.
/// </summary>
public sealed class ModuleEventBusKafkaOption : ModuleOptions<ModuleEventBusKafka>
{
    /// <summary>
    /// Gets or sets the cluster used by the native Kafka EventBus provider.
    /// </summary>
    /// <remarks>
    /// This value is set by the Kafka provider registration extension.
    /// When it is <see langword="null"/>, registering the module will not replace the default
    /// distributed EventBus provider.
    /// </remarks>
    public KafkaClusterConfig? DirectEventBusCluster { get; set; }

    /// <summary>
    /// Gets or sets the default Kafka client id used when a cluster does not specify one.
    /// </summary>
    public string ClientId { get; set; } = "monica-eventbus-kafka";

    /// <summary>
    /// Gets or sets the Kafka consumer group prefix used by native EventBus subscriptions,
    /// monica-eventbus by default. Set a stable deployment scope; workload owner and optional
    /// keyed-bus segments are appended so replicas compete only for the same logical receiver.
    /// </summary>
    public string ConsumerGroupId { get; set; } = "monica-eventbus";

    /// <summary>
    /// Gets or sets the maximum native producer protocol request size, 1,000,000 bytes by default.
    /// Broker and topic limits must also admit the payload and protocol overhead.
    /// </summary>
    public int ProducerMessageMaxBytes { get; set; } = 1_000_000;

    /// <summary>
    /// Bounds each prepared send group: 100 messages and 1 MiB of captured body/metadata by default.
    /// Ordinary BulkPublishAsync splits its input; Outbox also caps groups by its available DeliveryConcurrency.
    /// Protocol framing and broker limits remain separate. Replace with positive limits to tune batching.
    /// </summary>
    public EventBatchLimits PublishBatch { get; set; } = new();

    /// <summary>
    /// Bounds collection for explicit distributed batch handlers: 100 records, 1 MiB and 50 ms by default.
    /// Each batch has one partition and transaction. By default an exhausted singleton blocks its partition.
    /// </summary>
    public KafkaEventBatchOptions ReceiveBatch { get; set; } = new();

    /// <summary>Maximum partitions dispatched concurrently per subscription. Defaults to four; use one to serialize this member's handlers.</summary>
    public int MaxConcurrentPartitions { get; set; } = 4;

    /// <summary>Completed records per commit across this member's partitions, 64 by default. One delivers singletons
    /// even to batch handlers and waits for confirmation before the next record in the same partition.</summary>
    public int CommitBatchSize { get; set; } = 64;

    /// <summary>Target maximum age of a completed prefix before attempting a commit. Defaults to 250 ms; idle polling can flush earlier.</summary>
    public TimeSpan CommitInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Overrides by exact topic, service key and workload owner. Single delivery defaults to LogAndSkip and batch delivery to Block.</summary>
    public List<KafkaSubscriptionFailurePolicy> SubscriptionFailurePolicies { get; set; } = [];

    /// <summary>
    /// Retries after the first failed Kafka receive attempt. Defaults to one. Zero disables retries.
    /// Processing errors, timeouts and independent handler cancellation share this budget.
    /// Broker redelivery starts a fresh budget. Shutdown leaves the offset uncommitted.
    /// </summary>
    public int MessageRetryCount { get; set; } = 1;

    internal void ValidateConsumerSettings()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MessageRetryCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxConcurrentPartitions, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(CommitBatchSize, 1);
        if (CommitInterval.TotalMilliseconds is < 1 or > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(CommitInterval));

        var groups = new HashSet<(string Topic, string? ServiceKey, string? WorkloadOwner)>();
        foreach (var policy in SubscriptionFailurePolicies)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(policy.Topic);
            if (!groups.Add((policy.Topic, policy.ServiceKey, policy.WorkloadOwner)))
                throw new ArgumentException($"Duplicate Kafka subscription failure policy for '{policy.Topic}', service '{policy.ServiceKey}', owner '{policy.WorkloadOwner}'.");
            KafkaDeliveryFailure.Validate(policy.Action, policy.Topic, policy.DeadLetterTopic);
        }
    }

    internal KafkaSubscriptionFailurePolicy ResolveFailurePolicy(string topic, string? serviceKey, string? owner, bool isBatch)
        => SubscriptionFailurePolicies.SingleOrDefault(policy => policy.Topic == topic && policy.ServiceKey == serviceKey
            && policy.WorkloadOwner == owner)
            ?? new(topic, isBatch ? KafkaFailureAction.Block : KafkaFailureAction.LogAndSkip, serviceKey, owner);

    /// <summary>
    /// Gets or sets the native producer delivery deadline including retries, two minutes by default.
    /// Keep this below the repository Outbox delivery lease. Cancellation stops admission; transport tasks
    /// retain admitted native sends until delivery reports arrive. Outbox may stop waiting earlier while retaining
    /// capacity. Ambiguous acknowledgments and Outbox replay still require receiver deduplication.
    /// </summary>
    public TimeSpan ProducerDeliveryTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Gets or sets the initial per-partition fetch size for native EventBus consumers, 1 MiB by default.
    /// librdkafka may increase this limit to retrieve an existing larger batch.
    /// </summary>
    public int ConsumerFetchMessageMaxBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Gets or sets the native EventBus consumer fetch response target, 50 MiB by default.
    /// The first batch can exceed this target so an existing large message does not block progress.
    /// </summary>
    public int ConsumerFetchMaxBytes { get; set; } = 50 * 1024 * 1024;

    /// <summary>Optional native response ceiling in bytes. Unset uses the native default. To admit a large first batch
    /// with a smaller fetch target, include its wire overhead and allow at least the total fetch target plus 512 bytes.</summary>
    public int? ConsumerReceiveMessageMaxBytes { get; set; }

    /// <summary>
    /// Gets or sets the native consumer maximum interval between polls, five minutes by default.
    /// Include the complete handler transaction time and use at least <see cref="ConsumerSessionTimeout"/>.
    /// Exceeding this interval can transfer the partition to another replica and cause redelivery.
    /// </summary>
    public TimeSpan ConsumerMaxPollInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets or sets the native consumer heartbeat session timeout, 45 seconds by default.
    /// The broker must allow the configured value through its group session timeout limits.
    /// </summary>
    public TimeSpan ConsumerSessionTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Gets or sets the policy when a native EventBus partition has no usable committed offset.
    /// The default Error policy requires explicit offset provisioning during cutover; choose
    /// Earliest or Latest deliberately for a new environment. Existing valid commits take precedence.
    /// </summary>
    public Confluent.Kafka.AutoOffsetReset AutoOffsetReset { get; set; } = Confluent.Kafka.AutoOffsetReset.Error;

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
    /// Gets or sets the maximum time the native Kafka producer waits while flushing on disposal.
    /// </summary>
    public TimeSpan ProducerFlushTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets the delay between native Kafka transport recovery attempts after an error.
    /// Processing retries use <see cref="ModuleEventBusKafkaOption.MessageRetryCount"/> and run within the delivery.
    /// </summary>
    public TimeSpan ConsumerErrorBackoff { get; set; } = TimeSpan.FromSeconds(5);

}
