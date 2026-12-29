# Publish and receive events

`monica.AddEventBus()` registers handler discovery, the subscription registry and `IEventReceiveDispatcher`. Custom transports deliver incoming messages through that dispatcher. Select one provider per bus key. Inject a scoped `IEventBus` for publication. For application event and handler templates, follow `$monica-application-building-blocks` (`references/templates/domain-event.md` and `references/templates/event-handler.md`).

## Local and distributed setup

Select `UseInProcess()` for awaited calls within one host. Each handler owns a fresh DI scope and transaction. In Manual mode eligible in-process handlers remain active. Role placement still determines which handlers are eligible. Only cross-host subscriptions can use `[ReceiveOnEachInstance]`.

```csharp
public sealed record OrderApproved(Guid OrderId);

public sealed class OrderApprovedHandler(ILogger<OrderApprovedHandler> logger)
    : IEventHandler<OrderApproved>
{
    public Task HandleEventAsync(OrderApproved eventData, CancellationToken cancellationToken)
    {
        logger.LogInformation("Approved order {OrderId}", eventData.OrderId);
        return Task.CompletedTask;
    }
}

builder.AddMonica(monica => monica.AddEventBus().UseInProcess());
await eventBus.PublishAsync(new OrderApproved(orderId), cancellationToken: cancellationToken);
```

- Choose a stable wire name with `[EventName("orders.approved.v1")]`. For a wrapper with exactly one type argument, `[GenericEventName(Prefix = "audit.", Postfix = ".v1")]` wraps the resolved payload name, including its own name provider. The fallback for an unnamed event is its CLR full name. Outbox events require a directly declared name provider.
- **Exact type and topic matching:** `PublishAsync<TEvent>` and `BulkPublishAsync<TEvent>` match exact event types (base-type handlers do not receive derived events).
- **Discovery and scope.** `AddEventBus()` registers discovered concrete handlers and their single and batch contracts as transient services. Earlier concrete registrations retain their lifetimes. `DisableAutoDiscovery` disables automatic subscriptions while keeping handlers available in DI. Closed generic handlers registered explicitly by concrete type also participate in subscriptions. Each delivery activates handlers in a fresh asynchronously disposed DI scope. Even immediate local handlers execute independently of the publisher. A later publisher rollback cannot undo a handler commit. With UnitOfWork registered, handlers default to automatic transactions. Use [`ExecutionTransaction`](../../monica-infra-persistence/references/transactions.md) on `HandleEventAsync` to change that default.
- **Message identity:** envelopes allocate UUIDv7 (`D` format) once; Outbox/receive retries preserve it.
- Choose `AddEventBusKafka().UseKafkaProvider(cluster)` for external delivery. `AddConfiguredCluster(cluster)` only exposes a cluster to the Kafka console. Use `UseNoOp()` only to discard ordinary notifications in tests.
- Add a named provider with `UseInProcess("audit")` or `UseProvider<TProvider>(locality, serviceKey)`. Resolve `IEventBus` by the same nonblank key. The default bus uses a null key. Each provider derives from `EventBusBase`, implements `IEventTransport` and declares its locality at registration. Use `EventTransportLocality.InProcess` for providers confined to the publishing host. Keep key bindings consistent across replicas.
- Return one `EventSendResult` from `SendAsync`. Return `Accepted` only after acknowledgment, `Failed` for a known rejection and `Unknown` when acceptance is ambiguous. Immediate publication calls `EnsureAccepted()` to propagate errors. Keep the underlying send task alive through completion even when the caller stops waiting. A record exceeding the batch byte limit takes the single-send path.
- **Database-coupled delivery:** mark the event `[Outbox]` and follow [transactional events](../../monica-infra-persistence/references/transactional-events.md) for writable-root staging, retries, and `[Inbox]` deduplication. Read-only roots permit ordinary immediate publication, not Outbox publication.

## Native Kafka setup and consumer ownership

Monica Kafka EventBus runtime does not create, modify or delete topics, and consumers default to no automatic creation; see `$monica-application-deployment` (`references/05-kafka-topic-delivery.md`).

```csharp
builder.AddMonica(monica =>
{
    monica.AddEventBusKafka(options =>
    {
        options.ConsumerGroupId = "orders.site-a-dev";
        options.AutoOffsetReset = AutoOffsetReset.Earliest;
    }).UseKafkaProvider(new KafkaClusterConfig
    {
        ClusterId = "orders",
        BootstrapServers = "localhost:9092"
    });
});

[EventName("orders.approved.v1")]
public sealed record DistributedOrderApproved(Guid OrderId);

[EventSubscriptionOwner("orders.notifications")]
public sealed class OrderApprovedReceiver(ILogger<OrderApprovedReceiver> logger)
    : IEventHandler<DistributedOrderApproved>
{
    public Task HandleEventAsync(DistributedOrderApproved message, CancellationToken cancellationToken)
    {
        logger.LogInformation("Approved order {OrderId}", message.OrderId);
        return Task.CompletedTask;
    }
}
```

- **Consumer groups:** `ConsumerGroupId` (default `monica-eventbus`) is a prefix. Effective groups are `<prefix>.default` (unowned) or `<prefix>.owner.<encoded-owner>` (owned), plus `.bus.<encoded-service-key>` for keyed buses. Replicas of the same workload owner compete in one group; distinct owners each receive their own copy.
- **Per-instance delivery (`[ReceiveOnEachInstance]`):** appends `.instance.<host-run-guid>` to both the Kafka group and Inbox consumer identity; fresh hosts start at the current end and offline instances have no delivery guarantee. Gate client streams on `IsTransportReady` for the subscriptions they require. A per-instance receiver needs a nonempty assignment with resolved positions. A shared group member can receive an empty assignment. See [transport health and recovery](event-bus-diagnostics.md#separate-registration-state-from-transport-health).
- **Kafka delivery** leaves an unaccepted offset uncommitted when the selected receiver closes before dispatch. It bypasses processing retries, skips and dead letters for that input. Successfully handled prefixes remain eligible for settlement.
- **Producer & offset semantics:** producer uses idempotence + `Acks.All` with native headers (`monica-message-id`, `monica-source`, `monica-event-name`); consumer auto-commit is disabled and offsets commit only after all targeted handlers and transactions complete. Account for one dedicated polling thread per active `(bus, topic, owner)`.

Key `ModuleEventBusKafkaOption` defaults:

| Option | Default | Notes |
| --- | --- | --- |
| `AutoOffsetReset` | `Error` | Fails visibly when no valid committed offset exists; set `Earliest`/`Latest` explicitly for new environments |
| `ProducerMessageMaxBytes` | `1_000_000` | Align with broker/topic message limits |
| `ProducerDeliveryTimeout` | 2 min | Keep below Outbox `DeliveryLease` |
| `ConsumerMaxPollInterval` | 5 min | Must cover collection + all processing retries + transaction commit |
| `ConsumerSessionTimeout` | 45 s | Must fit broker group session bounds |
| `ConsumerErrorBackoff` | 5 s | Delay between transport recovery attempts |
| `ProducerFlushTimeout` | 10 s | Maximum producer flush wait on shutdown |

When the largest accepted batch exceeds the routine fetch target, set `ConsumerReceiveMessageMaxBytes` to admit its framed response (at least `ConsumerFetchMaxBytes + 512`). Unset keeps the native default.

## Bounded transport batches

`BulkPublishAsync` keeps one event contract and identity per item (still staging inside the transaction for `[Outbox]` events). For immediate Kafka publication, providers implementing `IEventBatchTransport` send bounded native groups (`ModuleEventBusKafkaOption.PublishBatch` defaults to `new EventBatchLimits(maxMessages: 100, maxBytes: 1024 * 1024)`):

```csharp
builder.AddMonica(monica =>
    monica.AddEventBusKafka(options =>
        options.PublishBatch = new EventBatchLimits(maxMessages: 64, maxBytes: 512 * 1024))
        .UseKafkaProvider(cluster));
```

- Bulk publication splits consecutive items by route, count, and captured bytes, stopping at the first failed group (`AggregateException`); earlier groups or accepted neighbors may already be persisted—use Outbox for automatic retry with stable identities.
- Outbox invokes `IEventBatchTransport` directly (see [Outbox delivery and maintenance](../../monica-infra-persistence/references/transactional-events.md#outbox-delivery-and-maintenance)). Bulk publishing does not imply batch receiving.

## Explicit batch consumers

Implement `IBatchEventHandler<TEvent>` with `HandleBatchAsync(IReadOnlyList<TEvent>, CancellationToken)` when a consumer can combine database work. Never implement both single and batch contracts for the same event; a batch subscription exclusively owns its `(topic, serviceKey, workloadOwner)`.

- **Collection window:** `ModuleEventBusKafkaOption.ReceiveBatch` defaults to `new KafkaEventBatchOptions(maxMessages: 100, maxBytes: 1024 * 1024, maxWait: TimeSpan.FromMilliseconds(50))`. Windows are grouped by partition preserving offset order, and each group runs in one fresh scope and automatic execution transaction (`IEventBatchDeliveryContext.Current` aligns with payloads; `IEventDeliveryContext.Current` is `null`).
- **Bisecting on failure:** on handler failure, the provider bisects the failed batch until it can report a completed ordered prefix, then resumes with the outstanding suffix; isolated singletons use `ModuleEventBusKafkaOption.MessageRetryCount`. Default batch failure action is `Block` (blocks the affected partition at its first exhausted singleton and leaves its suffix uncommitted). Pair with `[Inbox]` for durable batch deduplication (see [Inbox and timestamp behavior](../../monica-infra-persistence/references/transactional-events.md#inbox-and-timestamp-behavior)).

## Processing retries and dead letters

`ModuleEventBusKafkaOption.MessageRetryCount` defaults to **1 retry** after the first attempt (`0` disables retries). All processing exceptions, timeouts, malformed payloads, and handler-originated cancellations consume the same per-delivery budget in fresh scopes/transactions (host/transport shutdown cancels without consuming retries or committing offsets).

Kafka dispatches up to `MaxConcurrentPartitions` partitions concurrently per subscription (default 4). Choose keys and protect shared state for concurrent partitions. A limit of one serializes work within this subscription member. Completed prefixes commit at `CommitBatchSize` (64), `CommitInterval` (250 ms), or idle. A size of one delivers singleton batches and requires confirmation before that partition starts another record. A retryable commit failure retries the checkpoint within the current assignment. Revocation, process loss or shutdown can replay work the broker has not confirmed. Keep external side effects idempotent.

After retries are exhausted, single-record Kafka delivery defaults to `LogAndSkip` and batch delivery defaults to `Block`. Override per exact `(topic, serviceKey, workloadOwner)` via `SubscriptionFailurePolicies`:

```csharp
builder.AddEventBusKafka(options => options.SubscriptionFailurePolicies.Add(
    new("orders", KafkaFailureAction.DeadLetter, WorkloadOwner: "fulfillment", DeadLetterTopic: "orders.failed")));
```

- `Block`: blocks the affected partition with the offset uncommitted for operator recovery; other assigned partitions continue.
- `LogAndSkip`: logs the failure and commits the next offset.
- `DeadLetter`: confirms delivery to a distinct same-cluster topic (with `monica-dlq-*` diagnostic headers) before committing the source offset.

## Manual delivery and held subscriptions

With `Application:AutonomousWork = false`, eligible distributed subscriptions stay `Held` (the Kafka worker does not start), ineligible owners stay `Disabled`, and passive local subscriptions remain active.

- **Production qualified dispatch:** `IEventReceiveDispatcher.DispatchSelectedAsync` requires every selected subscription to be active and compatible (used by [shared physical stores](../../monica-infra-persistence/references/transactional-events.md#shared-physical-stores); never runs `Held` handlers).
- **Local testing:** call `IEventReceiveDispatcher.DispatchTestAsync(message, selectedIds, ct)` or `DispatchTestBatchAsync(messages, subscriptionId, ct)` against `Active` or `Held` subscriptions. It runs the real handler, transaction, and Inbox pipeline without broker publication, subscription activation, or offset commits.
- For monitor UI and broker console tools, see [EventBus diagnostics](event-bus-diagnostics.md) and [Kafka console](kafka-console.md).
