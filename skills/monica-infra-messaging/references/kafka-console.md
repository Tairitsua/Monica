# Inspect Kafka broker evidence

The scoped `KafkaConsoleFacade` and console require `Kafka.View` for sensitive cluster, consumer and message reads. Grant `Kafka.Probe` to test a configured broker from the host. `Kafka.Manage` controls cluster edits, topic creation and deletion, partition and retention changes, and clearing topic data. These permissions apply to the console independently of application producers and consumers.

Install `Monica.Kafka.UI` and register `monica.AddEventBusKafkaUI()` in an ASP.NET Core web host to inspect clusters, topics, consumer groups, and offset performance on the Console surface under `/eventbus-kafka`. Shared Shell navigation is optional.

Topic creation accepts positive whole numbers for partition count, replication factor and retention in milliseconds. Leave retention empty to use the broker default. When editing an existing cluster, leaving its redacted SASL password empty preserves the stored secret.

## Configure clusters and storage

Use `Monica.EventBus.Kafka` and `AddKafkaManagement()` for the management backend without Razor. Its optional `UseEfCoreStore(...)` extension is in `Monica.Kafka.EfCore`. Native EventBus delivery also lives in `Monica.EventBus.Kafka`.

- Call `AddKafkaManagement().AddConfiguredCluster(cluster)` to expose a cluster in the console without selecting it as the EventBus transport, or `AddEventBusKafka().UseKafkaProvider(cluster)` to use it as both runtime transport and startup-owned console cluster.
- Set `ModuleKafkaManagementOption.ResolveConfiguredClusters` to supply additional dynamic console clusters.
- **Startup cluster precedence:** the cluster bound by `UseKafkaProvider(...)` takes precedence over console-managed definitions and rejects console upsert/delete (update it in startup configuration and restart).
- **Credentials & redaction:** cluster summaries omit SASL usernames/passwords; probes and admin commands resolve credentials server-side. Editing a console cluster with blank credentials keeps stored credentials intact.
- **EF Core persistence:** when using `UseEfCoreStore(...)`, the host owns `KafkaConsoleDbContext` migrations. For direct design-time construction pass EF options and the owning scope’s `IServiceProvider`. Apply [common infrastructure table layout](../../monica-infra-persistence/references/infrastructure-table-layout.md) in both runtime and design-time callbacks.

## Routes and workbench evidence

| Route | Purpose |
| --- | --- |
| `/eventbus-kafka` | Integration overview and cluster selection. |
| `/eventbus-kafka/workspaces/clusters` | Cluster definitions and connection probes. |
| `/eventbus-kafka/workspaces/topics` | Topic topology, retention, recent-message sampling (up to 20 records), and topic administration. |
| `/eventbus-kafka/workspaces/consumer-groups` | Group states, members, partition assignments, and lag/offset inspection. |
| `/eventbus-kafka/workspaces/performance` | Offset-based rate/skew sampling (default 5 s auto-refresh once verified). |

Use topic inventory, consumer-group lag and write-rate samples for drift audits and manual retirement; see `$monica-application-deployment` (`references/05-kafka-topic-delivery.md`) for declarative creation and retirement.

The overview distinguishes native EventBus, local Kafka DataChannels, both transports, management only and no configuration. Cluster and group provenance comes from live registrations on this host. A DataChannel can set `KafkaOptions.ClusterId` for an explicit management identity. Otherwise the console requires a unique full bootstrap endpoint set and security protocol match. Identical group names in different clusters are independent.

A workspace link can combine the selected `cluster` with a search term and filters. For example, `/eventbus-kafka/workspaces/topics?cluster=orders&q=invoice&scope=application&sort=name` lists matching application topics. Clearing filters preserves the cluster.

The consumer-group table shows current members and the partitions observed by the latest offset sample, including unassigned partitions. The inspector reports assigned partitions separately. For a group owned by the local Kafka EventBus runtime, the inspector offers **View EventBus subscriptions** when this host registers `AddEventBusUI()` and its page-access policy admits `/event-bus-monitor/subscriptions`.

Cluster configuration opens without broker reads. Other workspaces load their own inventory and reuse verified results for up to 30 seconds within the same circuit. Refresh rechecks the selected direct cluster. Topic definitions and group membership appear before offset enrichment. With `EnablePerformanceAutoRefresh` enabled (default), overview and groups refresh missing or stale metrics once after rendering. Only the performance workspace polls cluster-wide metrics periodically; group inspectors sample their selected group.

Key evidence rules:
- **Validity flags:** check `KafkaClusterSummary.HasTopicInventory` / `HasConsumerGroupInventory` and `KafkaPerformanceSnapshot.HasMetadataSnapshot` before treating zero counts as verified empties. Untested is distinct from connection failure.
- **Offset vs application semantics:** retained-message estimates use broker watermarks (latest minus earliest offset), not application acknowledgments; rates require at least two comparable offset samples.
- **JMX caveat:** `JmxEndpoint` is configuration metadata only (`IncludesJmxMetrics` is always `false`; no JMX collector is active).
- The console calls the scoped facade in process. See $monica-infra-ui (`references/shell-and-access.md`).
