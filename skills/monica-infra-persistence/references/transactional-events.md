# Transactional events and delivery

Register the primary repository context and its UnitOfWork [transaction boundary](transactions.md) before configuring durable events.

## Choose the event boundary

| Need | Pattern | Transaction / Scope |
| --- | --- | --- |
| Domain effects that must finish **before** commit | `IDomainEventQueue` + `IDomainEventHandler<TEvent>` | Runs in the publisher's scope and transaction; exceptions abort commit. Keep free of external side effects. |
| Immediate in-process reactions | `ILocalEventBus` + `ILocalEventHandler<TEvent>` without `[Outbox]` | Publication awaits handlers in independent scopes. Failures propagate but cannot undo committed writes. |
| Best-effort process-local work after commit | [`IUnitOfWork.OnCommitted`](transactions.md#work-after-a-successful-commit) | The owner awaits it once after success. No crash recovery or retry. |
| Reliable local delivery after commit | `[Outbox]` + `ILocalEventBus` + `ILocalEventHandler<TEvent>` | Staged with the write; delivered at least once in a separate scope after commit, without a distributed transport. |
| Durable cross-process notifications after commit | `[Outbox]` EventBus event + distributed handler (+ `[Inbox]` for receive deduplication) | Staged in the primary context transaction; delivered at-least-once after commit. |

Before-commit effects, Outbox staging and Inbox processing require a writable [root operation](transactions.md#query-contracts-and-failure-propagation). For entity CRUD projections, `EntityChangedLocalEventHandler<TEntity>` is a local consumer.

Queue and publish before the final flush, including during domain-event draining. Abort stops subsequent handlers/events and prevents staging from an aborted preparation. Publish before saving: public Outbox staging also rejects while its owner is saving, even during an early explicit save. Registered entity-event projections remain the supported capture path during saves.

For application event and handler templates, follow `$monica-application-building-blocks` (`references/templates/domain-event.md` and `references/templates/event-handler.md`).

## Enable Outbox on the primary context

Call `AddOutbox<OrdersDbContext>()` once per context and generate its EF migration:

```csharp
var repository = monica.AddRepository()
    .AddRepositoryDbContext<OrdersDbContext>((_, db) => db.UseSqlite(connectionString));
repository.AddOutbox<OrdersDbContext>();
```

- `AddOutbox` requires EventBus and HostedService automatically, but does **not** select a distributed transport. For distributed delivery configure a transport provider via `monica.AddEventBus()`. See `$monica-infra-messaging` → `references/event-bus.md`.
- Resolve `ILocalEventBus` or `IDistributedEventBus`, repositories, and `IUnitOfWorkManager` from the **same DI scope** inside the write operation. Successful Outbox `PublishAsync` confirms staging only; consumers still need idempotency.
- **Activation and quarantine:** `Application:AutonomousWork = false` (Manual mode) and `EnableWorker = false` hold background workers while keeping staging and explicit dispatchers available. A quarantined context stops new claims, wakes idle polling, and throws `RoleUnavailableException` on explicit `DrainAsync` / `CleanupAsync` while letting in-flight sends settle.
- **Table layout & projections:** Outbox, Inbox, and `MonicaLeases` support [common infrastructure table layout](infrastructure-table-layout.md). `AddEntityEventProjections<TContext>` stages side-effect-free entity projections during save and requires Outbox on the primary context. When multiple contexts map the same physical Outbox/Inbox tables, choose exactly one migration owner and set `ExcludeFromMigrations = true` on all others.

## Native Outbox insertion

`RepositoryOutboxOptions.UseBulkInsert` defaults to `false`. Opt in only on a physical context with a registered `IBulkInsertProvider` (see [prepared-row insertion](repositories.md#insert-prepared-rows-through-a-native-provider); logical sharding coordinators keep the ordinary EF path):

```csharp
repository.UseBulkInsert<OrdersDbContext, ApplicationBulkInsertProvider>()
    .AddOutbox<OrdersDbContext>(options => options.UseBulkInsert = true);
```

Native insertion writes already-serialized pending messages after the business flush without falling back to EF on error; `BulkPublishAsync` still stages individual events and does not imply batch consumption.

## Shared physical stores

When several business contexts use one physical Outbox, register their repository contexts and declare the storage context and its delivery policy once.

```csharp
repository.AddSharedOutboxStore<MessagingDbContext>("application-messages",
        options => options.DeliveryConcurrency = 8)
    .AddOutboxWriter<OrdersDbContext, MessagingDbContext>()
    .AddOutboxWriter<BillingDbContext, MessagingDbContext>();
monica.AddHostedService(options => options.FailFastOnStartupError = true);
```

- Each writer stages rows inside its own business transaction and excludes the shared tables from migrations. The store context owns migrations, claims, delivery, cleanup and backlog sampling. Only eligible writer roles start the worker. When a role is quarantined, its in-flight deliveries drain before another eligible role takes over.
- Automatic startup resolves the physical store once for all its declared writers. The first transaction that stages a message compares the writer's actual connection and mapped table against the declared store before committing. The comparison uses local metadata. PostgreSQL and GaussDB require an explicitly mapped Outbox schema for this registration. SQLite supports persistent databases and named shared memory databases.
- Use one store declaration per key and physical table. Writers inherit the store's policy and read-only `SharedStoreKey`. Use `AddOutbox<TContext>` for a context that owns its own table.
- Shared workers claim only rows whose stored `DeliveryTarget` they can serve. Local delivery requires an exact match with the full set of typed handlers registered at publication. All must be active. Delegate subscriptions are rejected.
- **Ordered streams:** implement `IOrderedOutboxEvent.GetOutboxOrder()` (stream UUID + positive position) to claim only the first undelivered position per stream key across replicas while other streams progress concurrently (at-least-once delivery still applies; consumers retain deduplication).

### Changing local handlers

Adding or removing a local handler changes the shared Outbox destination. So does changing the full type name or assembly name of the event or a handler. An assembly version change alone leaves the destination intact.

Flag affected events before deployment. The new version cannot claim rows for the old destination. If those deliveries still matter, let the old version drain them before retiring it or plan how the application will reconcile them.

## Outbox delivery and maintenance

Delivery runs on every active replica using atomic claims (`UPDATE ... RETURNING` with `FOR UPDATE SKIP LOCKED` on PostgreSQL/GaussDB). Cleanup and backlog sampling elect one maintenance owner per physical table through `MonicaLeases` or an advisory keyed Redis lease selected with `MaintenanceLeaseStore = new LeaseStoreSelection(...)`. For the choice of provider, see `$monica-infra-coordination` → `references/leases.md#provider-selection-and-redis`.

- Commit wakes the affected worker on this host. Other replicas poll. Full passes with progress continue immediately. Scan errors and wholly failed passes wait the full interval.
- Resolve `OutboxDispatcher<TContext>` from DI. Manual `DrainAsync` runs outside ambient transactions, shares worker capacity and returns the acknowledgment count.
- When the selected transport implements `IEventBatchTransport`, the dispatcher groups distributed rows by `(serviceKey, topic)` within `DeliveryConcurrency` and provider limits. It acknowledges accepted sequences in chunks of up to 100. Failed or ambiguous batches never fall back to single sends; claims expire for safe replay. See `$monica-infra-messaging` → `references/event-bus.md#bounded-transport-batches`.

| Option | Default | Behavior |
| --- | --- | --- |
| `BatchSize` | `100` | Max messages claimed per delivery pass |
| `DeliveryConcurrency` | `1` | Store-wide limit. From two slots, local and distributed workers each reserve one for the other |
| `DeliveryLease` | `5 min` | Claim lifetime (includes claim round trip and conservative safety margin) |
| `PollInterval` | `5 s` | Fallback scan interval and delay after failure |
| `CleanupBatchSize` | `1,000` | Max expired rows deleted per statement |
| `CleanupInterval` / `CleanupTimeBudget` | `1 min` / `2 s` | Maintenance interval and per-pass elapsed budget checked between commits |
| `DeliveredRetention` | `7 days` | Retention window for acknowledged rows (pending rows never expire) |
| `InboxRetention` | `null` | Keep receipts indefinitely. A positive window enables [receipt cleanup](#inbox-and-timestamp-behavior) |
| `MaintenanceLease` (`Duration` / `StandbyInterval` / `OperationTimeout`) | `30 s` / `5 s` / `5 s` | Independent lease renewal every 10 s; `OperationTimeout` must stay below `Duration / 3` |

## Inbox and timestamp behavior

Enable `AddInbox<OrdersDbContext>()`, migrate `MonicaInbox`, and mark the handler class or method `[Inbox("stable.consumer.name")]`. Receipts, business writes, and outgoing Outbox rows share the primary context's transaction.

- For automatic cleanup, call `AddInbox<TContext>()` on the physical Outbox store, set `InboxRetention` beyond all retry and replay windows, and migrate the `ReceivedAtUtc` index. Replays after deletion can repeat effects. Manual `CleanupAsync` and the worker each use one budget and count across both tables.
- Keep consumer names stable across deployments. For `[ReceiveOnEachInstance]`, Inbox appends `.instance.<host-run-guid>` (reserve 42 characters inside the 200-char column).
- **Batch Inbox:** `[Inbox]` also supports `IDistributedBatchEventHandler<TEvent>`, deduplicating `(Source, MessageId)` in chunks of up to 100 pairs and skipping the handler if every item is a duplicate. Prefer `AddRange` when entity projections/audit are required; native `IBulkWriter` bypasses entity events.
- **Application-owned retry in a fresh scope:** forward `new EventDeliveryExecutionFeature(originalMetadata)` in `ExecutionFeatureCollection` so Inbox keeps the original `(Source, MessageId)` atomically across a fresh scope after a known rollback (never retry ambiguous commits).
- **UTC timestamp storage:** Outbox and Inbox map UTC instants into `timestamp` columns as `DateTimeKind.Unspecified` parameters and restore `DateTimeKind.Utc` on read. Do not convert them to local time or enable a global legacy PostgreSQL timestamp switch.
- For transport delivery beyond the database transaction, see EventBus (`$monica-infra-messaging` → `references/event-bus.md`); for JobScheduler durability, see scheduler (`$monica-infra-jobs` → `references/scheduler.md`).
