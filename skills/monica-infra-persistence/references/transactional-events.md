# Transactional events and delivery

Register the primary repository context and its UnitOfWork [transaction boundary](transactions.md) before configuring durable events.

## Choose the event boundary

| Need | Pattern | Transaction / Scope |
| --- | --- | --- |
| Domain effects that must finish **before** commit | `IDomainEventQueue` + `IDomainEventHandler<TEvent>` | Runs in the publisher's scope and transaction; exceptions abort commit. Keep free of external side effects. |
| Immediate in-process reactions | `UseInProcess()` + `IEventHandler<TEvent>` without `[Outbox]` | Publication awaits handlers in independent scopes. Failures propagate but cannot undo committed writes. |
| Best-effort process-local work after commit | [`IUnitOfWork.OnCommitted`](transactions.md#work-after-a-successful-commit) | The owner awaits it once after success. No crash recovery or retry. |
| Durable delivery on a single host | `[Outbox]` + `UseInProcess()` + `IEventHandler<TEvent>` | Staged with the write; delivered at least once in a separate scope after commit, without a distributed transport. |
| Durable cross-process notifications after commit | `[Outbox]` EventBus event + distributed handler (+ `[Inbox]` for receive deduplication) | Staged in the primary context transaction; delivered at-least-once after commit. |

Before-commit effects, Outbox staging and Inbox processing require a writable [root operation](transactions.md#query-contracts-and-failure-propagation).

Queue and publish before the final flush, including during domain-event draining. Abort stops subsequent handlers/events and prevents staging from an aborted preparation. Publish before saving: public Outbox staging also rejects while its owner is saving, even during an early explicit save. Registered entity-event projections remain the supported capture path during saves.

For application event and handler templates, follow `$monica-application-building-blocks` (`references/templates/domain-event.md` and `references/templates/event-handler.md`).

## Enable Outbox on the primary context

Call `AddOutbox<OrdersDbContext>()` once per context and generate its EF migration:

```csharp
monica.AddRepository()
    .AddDbContext<OrdersDbContext>(db => db.UseSqlite(connectionString))
    .AddOutbox<OrdersDbContext>();
```

- `AddOutbox` requires EventBus and HostedService automatically, but does **not** select a distributed transport. For distributed delivery configure a transport provider via `monica.AddEventBus()`. See `$monica-infra-messaging` → `references/event-bus.md`.
- Resolve `IEventBus`, repositories, and `IUnitOfWorkManager` from the **same DI scope** inside the write operation. Successful Outbox `PublishAsync` confirms staging only; consumers still need idempotency.
- **Activation** `Application:AutonomousWork = false` (Manual mode) and `EnableWorker = false` hold background workers while keeping staging and explicit dispatchers available. A delivery timeout stops the wait. The send keeps its scope and capacity until it finishes.
- **Table layout & projections:** Outbox and Inbox support [common infrastructure table layout](infrastructure-table-layout.md). `AddEntityEventProjections<TContext>` stages side-effect-free entity projections during save and requires Outbox on the primary context. When multiple contexts map the same physical Outbox/Inbox tables, choose exactly one migration owner and set `ExcludeFromMigrations = true` on all others.

## Native Outbox insertion

`RepositoryOutboxOptions.UseBulkInsert` defaults to `false`. Opt in only on a physical context with a registered `IBulkInsertProvider` (see [prepared-row insertion](repositories.md#insert-prepared-rows-through-a-native-provider); logical sharding coordinators keep the ordinary EF path):

```csharp
repository.UseBulkInsert<OrdersDbContext, ApplicationBulkInsertProvider>()
    .AddOutbox<OrdersDbContext>(options => options.UseBulkInsert = true);
```

Native insertion writes already-serialized pending messages after the business flush without falling back to EF on error; `BulkPublishAsync` still stages individual events and does not imply batch consumption.

## Shared physical stores

Declare the physical store once and bind each business writer to it. Register all three repository contexts using the same database and table mapping. PostgreSQL and GaussDB require an explicit schema. The storage context owns migrations. Apply the same ownership rule to Inbox tables.

```csharp
monica.AddRepository()
    .AddSharedOutboxStore<MessagingDbContext>(options => options.DeliveryConcurrency = 32)
    .AddOutboxWriter<OrdersDbContext, MessagingDbContext>()
    .AddOutboxWriter<BillingDbContext, MessagingDbContext>();
```

- Each writer stages messages inside its own transaction. Eligible writers share one delivery loop per physical store.
- Automatic startup resolves the physical store once for all its declared writers. The first transaction that stages a message compares the writer's actual connection and mapped table against the declared store before committing. The comparison uses local metadata. PostgreSQL and GaussDB require an explicitly mapped Outbox schema for this registration. SQLite supports persistent databases and named shared memory databases.
- Shared stores require cross-host transports. A default in-process provider fails composition. A named in-process target fails staging and cannot be claimed. A context-owned store registered through `AddOutbox<TContext>()` can use `UseInProcess()` when one host owns delivery.
- The database uses an empty `ServiceKey` for the default provider. Named keys are case-sensitive. Bind a key to the same transport across replicas. During an upgrade stop incompatible writers and drain pending in-process messages before removing the old route columns. Ensure the migration keeps lease tables still owned by other modules.
- **Ordered streams:** implement `IOrderedOutboxEvent.GetOutboxOrder()` (stream UUID + positive position) to claim only the first undelivered position per stream key across replicas while other streams progress concurrently (at-least-once delivery still applies; consumers retain deduplication).

## Outbox delivery and maintenance

Each active replica claims eligible rows and commits before sending. Run manual `DrainAsync` outside an ambient transaction. A claim token guards every settlement. Ordered streams wait for their pending predecessor, including delayed or leased rows.

- `IEventBatchTransport` groups by key and topic within count and byte limits. Oversized records take the single-message path. Only accepted messages are acknowledged. Known failures back off. Uncertain sends keep their claims until expiry. A timed-out operation retains its scope and capacity until the transport finishes.
- A full pass with at least one acknowledgment continues immediately. An idle, failed or incomplete pass waits for the poll interval. Public `DrainAsync` returns the acknowledgment count.
- After a full pass leaves unconfirmed rows, the local store can resume after its last claimed sequence. A fixed pending tail brings the scan back to earlier retries even under continuous writes. This hint is local to the process and gives no per-topic latency guarantee. The database still enforces leases, retry times and ordered predecessors.
- PostgreSQL and GaussDB use `FOR UPDATE SKIP LOCKED` for claims and bounded cleanup. Other providers use conditional EF updates and bounded deletes. Maintenance samples the first pending row by sequence, including unsupported keys. It warns about an old row even if no replica can claim it. Cleanup runs with up to ten percent jitter and needs no coordinator.

Inspect the host-local `Outbox` runtime resource per physical store. `Completed` and `LastProgressAt` advance only on confirmed database acknowledgments. A scan failure, incomplete pass or old sampled head can degrade the resource. An idle store with no confirmed progress starts at `Unknown`. Use [single-message diagnostics](troubleshooting.md#trace-one-outbox-message) to check a specific row.

With a host `IMeterFactory`, `Monica.Outbox` emits the following instruments tagged by `store` (physical context type). Shared writers use the same store.

| Instrument | Reading |
| --- | --- |
| `monica.outbox.claimed` / `monica.outbox.delivered` | Cumulative claims / confirmed database acknowledgments, including retries in claims |
| `monica.outbox.active` | Messages occupying delivery slots, including transports still running after a timeout |
| `monica.outbox.unconfirmed` | Unconfirmed attempts by `result` of `failed`, `unknown`, `deadline` or `ack`. A slow transport reports its result when it finishes. |
| `monica.outbox.pending_head.age` | Seconds at the last maintenance sample, zero for an empty store. No sample before maintenance runs. Collection performs no database reads. |

| Option | Default | Behavior |
| --- | --- | --- |
| `BatchSize` | `100` | Max messages claimed per delivery pass |
| `DeliveryConcurrency` | `1` | Max active messages across passes (also caps transport groups) |
| `DeliveryLease` | `5 min` | Claim lifetime (includes claim round trip and conservative safety margin) |
| `PollInterval` | `5 s` | Fallback for missed or remote wakeups and cooldown after failed scans or fully unsuccessful batches |
| `CleanupBatchSize` | `1,000` | Max expired messages or receipts deleted per SQL statement |
| `CleanupInterval` / `CleanupTimeBudget` | `1 min` / `2 s` | Maintenance interval and per-pass elapsed budget checked between commits |
| `DeliveredRetention` | `7 days` | Retention window for acknowledged rows (pending rows never expire) |
| `InboxRetention` | `null` | Keep Inbox receipts indefinitely. A positive duration enables bounded cleanup by `ReceivedAtUtc`. |

A local commit wakes the physical store's worker before application callbacks run, including when a projection added messages during the final flush. Polling covers other replicas. A full batch with at least one successful acknowledgment continues immediately.

## Inbox and timestamp behavior

Enable `AddInbox<OrdersDbContext>()`, migrate `MonicaInbox`, and mark the handler class or method `[Inbox("stable.consumer.name")]`. Receipts, business writes, and outgoing Outbox rows share the primary context's transaction. PostgreSQL and GaussDB insert receipts before handler execution using `ON CONFLICT ... DO NOTHING RETURNING`. A rolled-back receipt can be claimed again. On other providers concurrent attempts may both enter business code before the receipt primary key rejects one commit. Keep external side effects out of the handler transaction.

- To expire receipts, configure `InboxRetention` on the physical Outbox store, register `AddInbox` on its context and migrate the receipt timestamp index. Choose a window longer than every retry, replay and recovery interval. A message can execute again after its receipt expires. Cleanup alternates Outbox and Inbox batches under the same time budget and never deletes pending messages.
- Keep consumer names stable across deployments. For `[ReceiveOnEachInstance]`, Inbox appends `.instance.<host-run-guid>` (reserve 42 characters inside the 200-char column).
- **Batch Inbox:** `[Inbox]` also supports `IBatchEventHandler<TEvent>`, deduplicating `(Source, MessageId)` in input order and skipping the handler if every item is a duplicate. Prefer `AddRange` when entity projections/audit are required; native `IBulkWriter` bypasses entity events.
- **Application-owned retry in a fresh scope:** forward `new EventDeliveryExecutionFeature(originalMetadata)` in `ExecutionFeatureCollection` so Inbox keeps the original `(Source, MessageId)` atomically across a fresh scope after a known rollback (never retry ambiguous commits).
- **UTC timestamp storage:** Outbox and Inbox map UTC instants into `timestamp` columns as `DateTimeKind.Unspecified` parameters and restore `DateTimeKind.Utc` on read. Do not convert them to local time or enable a global legacy PostgreSQL timestamp switch.
- For transport delivery beyond the database transaction, see EventBus (`$monica-infra-messaging` → `references/event-bus.md`); for JobScheduler durability, see scheduler (`$monica-infra-jobs` → `references/scheduler.md`).
