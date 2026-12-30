# Inspect Kafka broker evidence

The scoped `KafkaConsoleFacade` and console require `Kafka.View` for sensitive cluster, consumer and message reads. Grant `Kafka.Probe` to test a configured broker from the host. `Kafka.Manage` controls cluster edits, topic creation and deletion, partition and retention changes, and clearing topic data. These permissions apply to the console independently of application producers and consumers.

Install `Monica.Kafka.UI` and register `monica.AddKafkaUI()` in an ASP.NET Core web host to inspect clusters, topics, consumer groups, and offset performance on the Console surface under `/kafka`. Shared Shell navigation is optional.

Topic creation accepts positive whole numbers for partition count, replication factor and retention in milliseconds. Leave retention empty to use the broker default.

## Configure cluster ownership

`AddKafkaManagement()` in `Monica.EventBus.Kafka` works without Razor or a configuration store. Use `.AddConfiguredCluster(cluster)` or `ResolveConfiguredClusters` for host-supplied read-only connections. The native `AddEventBusKafka().UseKafkaProvider(cluster)` transport reserves its ID and takes precedence over host and managed entries. Editing console settings never changes event delivery.

For an in-place editor, supply a Managed write target in the host. See $monica-infra-configuration (`references/typed-editing.md`).

```csharp
builder.AddMonica(monica =>
{
    monica.AddConfiguration(plan);
    monica.AddKafkaManagement(options => options.EnableClusterEditing = true);
    monica.AddKafkaUI();
});
```

Editing defaults to disabled. The module owns `OptionsKafkaClusters` at `Kafka:Clusters` with definition key `Monica.Kafka.Clusters`. A host can assign an export category with `SetCategory<OptionsKafkaClusters>(...)` in the Configuration module. The list `KafkaClusterConfigs` uses `ClusterId` as its stable key. Grant `Configuration.View` and `Configuration.Edit` alongside Kafka permissions for the default editor. Summaries and drafts omit both SASL credentials. Blank inputs preserve the corresponding stored values. Reopen a form on conflict. The console also flags a successful save for review when [write impact](../../monica-infra-configuration/references/runtime-changes.md#review-write-impact) is `NeedsReview` or `RestartRequired`, the editor reports warnings, or refreshing the workspace fails. Inspect the active cluster before relying on the change. Do not resubmit a committed edit to refresh the view.

Broker probes use private server-side settings. Sampling keeps the latest observation and the last complete offset baseline for the current connection. Missing totals stay unavailable. After a gap, rates average the full elapsed interval from the last complete baseline. Changing the broker target or restarting the process requires new samples before rates are available.

## Routes and workbench evidence

| Route | Purpose |
| --- | --- |
| `/kafka` | Integration overview and cluster selection. |
| `/kafka/clusters` | Cluster definitions and connection probes. |
| `/kafka/topics` | Topic topology, retention, recent-message sampling (up to 20 records), and topic administration. |
| `/kafka/groups` | Group states, members, partition assignments, and lag/offset inspection. |
| `/kafka/performance` | Offset-based rate/skew sampling (default 5 s auto-refresh once verified). |

Use topic inventory, consumer-group lag and write-rate samples for drift audits and manual retirement; see `$monica-application-deployment` (`references/05-kafka-topic-delivery.md`) for declarative creation and retirement.

The overview distinguishes native EventBus, local Kafka DataChannels, both transports, management only and no configuration. Cluster and group provenance comes from live registrations on this host. A DataChannel can set `KafkaOptions.ClusterId` for an explicit management identity. Otherwise the console requires a unique full bootstrap endpoint set and security protocol match. Identical group names in different clusters are independent.

A workspace link can combine the selected `cluster` with a search term and filters. For example, `/kafka/topics?cluster=orders&q=invoice&scope=application&sort=name` lists matching application topics. Clearing filters preserves the cluster.

The consumer-group table shows current members and the partitions observed by the latest offset sample, including unassigned partitions. The inspector reports assigned partitions separately. For a group owned by the local Kafka EventBus runtime, the inspector offers **View EventBus subscriptions** when this host registers `AddEventBusUI()` and its page-access policy admits `/events/subscriptions`.

Cluster configuration opens without broker reads. Other workspaces load their own inventory and reuse verified results for up to 30 seconds within the same circuit. Refresh rechecks the selected direct cluster. Topic definitions and group membership appear before offset enrichment. With `EnablePerformanceAutoRefresh` enabled (default), overview and groups refresh missing or stale metrics once after rendering. Only the performance workspace polls cluster-wide metrics periodically; group inspectors sample their selected group.

Key evidence rules:
- **Validity flags:** check `KafkaClusterSummary.HasTopicInventory` / `HasConsumerGroupInventory` and `KafkaPerformanceSnapshot.HasMetadataSnapshot` before treating zero counts as verified empties. Untested is distinct from connection failure.
- In **Topics**, inspect partition leaders, in-sync vs assigned replica counts and broker errors. Under-replication warrants investigation even when a leader exists. Partial offset replies keep the successful partitions. An incomplete sample leaves affected totals unavailable. Rates need two comparable samples.
- In **Consumer groups**, compare committed offset C with the first retained offset L and log end H. For C = 70, L = 95 and H = 200, full lag is 130, the gap below retention is 25 and retained lag is 105. These are offset spans. Compaction and other holes prevent inferring a count of lost records. An unset commit, missing range or commit ahead of the sampled end gives unknown lag. Refresh before diagnosing a reset.
- A caught-up group can still have skipped or dead-lettered work. Check [EventBus diagnostics](event-bus-diagnostics.md#separate-registration-state-from-transport-health) on the consuming host.
- **JMX caveat:** `JmxEndpoint` is configuration metadata only (`IncludesJmxMetrics` is always `false`; no JMX collector is active).
- The console calls the scoped facade in process. See $monica-infra-ui (`references/shell-and-access.md`).
