# Deliver Kafka topics

Manage Kafka topics as declarative deployment infrastructure, not as application startup side effects. Keep `auto.create.topics.enable=false` on production brokers. Ordinary application replicas receive only the required data-plane ACLs (topic `Read`/`Write` and necessary group access), not topic administration rights. This avoids competing topic creation and configuration drift during rolling upgrades.

## Declare product defaults and site differences

| Owner | Declaration |
| --- | --- |
| Product topic catalog | One catalog (for example, `kafka-topics.json`) alongside the chart or deployment sources. Include every distributed EventBus topic, including publish-only events and each `DeadLetterTopic`, and product-owned Kafka DataChannel topics. Declare their default business specifications. |
| Site or environment overrides | The site values file supplies cluster access, baseline replication, per-topic partition or configuration overrides, explicit partition-increase permission and the reconciliation switch. Do not copy the product catalog into site values. |

Keep environment replication out of business event contracts. Resolve the replication factor (`RF`) from an environment value or the broker default (creation with `-1` on brokers and clients supporting KIP-464). Validate the resolved value and its required minimum. Monica Kafka producers use `Acks.All` with idempotence. Require `min.insync.replicas <= RF`: typical production values are `RF=3`, `min.insync.replicas=2`, and a single-node development cluster uses `1` for both.

## Reconcile once before advancing workloads

Serialize reconciliation per target Kafka cluster across releases and operators. Use one release Job (for example, a Helm `pre-upgrade` hook), a CI/CD Job with Kafka CLI or a `Confluent.Kafka` `AdminClient` runner, or a GitOps operator such as Strimzi `KafkaTopic` or Terraform. Select a runner that enforces the same change policy, including protection against deletion by a declarative operator. A `post-install` hook can initialize a newly installed broker before dependent application workloads are admitted; otherwise prepare topics before installing the application. Disable reconciliation for ordinary image-only releases when no topology or configuration is changing.

For local development without Helm, use the same product catalog with a lightweight initialization script or development tool. Do not maintain a second topic inventory.

| Requested change | Reconciliation policy |
| --- | --- |
| Missing declared topic | Create using the catalog and site overrides. Validate `RF <= brokerCount`; never silently lower `RF` because brokers are temporarily unavailable. |
| Increase existing partition count | Require explicit per-topic permission (for example, `allowPartitionIncrease: true`). Increasing partitions changes key-to-partition hash mapping and cannot be undone by Helm rollback. Compatible producers and consumers must already be deployed. |
| Decrease partition count | Reject in preflight. Kafka does not support shrinkage; migrate to a new topic instead. |
| Change existing replication factor | Reject in preflight; use a separately reviewed partition replica reassignment. |
| Change dynamic topic settings | Compare with effective settings, including inherited broker defaults. Allow extending `retention.ms` or `retention.bytes` or setting either to `-1` (unlimited); never shorten retention automatically. Align `max.message.bytes` with broker and Monica client limits (`ProducerMessageMaxBytes`, `ConsumerReceiveMessageMaxBytes`). |
| Omit a previously declared topic or setting | Preserve the live topic and settings. Never delete topics or reset settings automatically. |

Preflight the full plan before any write, recheck the affected live state immediately before each write, and read back the final state. A failure at any stage blocks application upgrades. Do not blindly retry a write with an unknown outcome (for example, set Job `backoffLimit: 0`); reread the broker after a timeout before deciding whether another write is necessary. Retain the plan and verification evidence.

## Rename or retire a topic

Kafka cannot rename a topic in place. Use an expand-contract migration: declare the new topic, prepare dual consumption, draining or bridging as appropriate, switch writes, verify zero writes and zero consumer-group lag on the old topic, then retire it.

For an old or apparently unsubscribed topic, use the [Kafka console](../../monica-infra-messaging/references/kafka-console.md) to verify no active consumer groups, zero lag and a sustained zero write rate. Revoke write ACLs if necessary. Optionally shorten retention in a separate reviewed retirement step and observe the result. Delete the topic only after manual approval; include obsolete dead-letter topics and consumer groups in that review and cleanup. Absence from the catalog or local subscription registry is not proof of obsolescence.

## Keep the catalog aligned with code

Record the adopted catalog path, override keys and synchronization rules in the repository's [project application specification](../../monica-application/references/02-project-specification-skill.md). Use an automated consistency test against the host's actual discovered distributed subscriptions, declared publishing contracts (including closed generic contracts), and configured dead-letter topics. Require every such topic to be in the product catalog when code changes. Additional catalog entries can still serve external consumers or be awaiting reviewed retirement.
