# JobScheduler

Register `AddJobScheduler()`, select a store, and provide a scope key inside `builder.AddMonica(...)`. The module automatically registers its HostedService and HealthCheck dependencies and discovers concrete `RecurringJob` and `TriggeredJob<TArgs>` types in the host's type-discovery scope.

```csharp
builder.AddMonica(monica =>
{
    monica.AddJobScheduler()
        .UseInMemoryStore()
        .UseSchedulerScope("orders-dev");
});
```

Both `UseInMemoryStore()` and `UseEfCoreStore(...)` return the scheduler registration, so chain `UseSchedulerScope(scopeKey)` after either selection. The required scope key defaults to `Deployment:Scope`. All automatic replicas sharing one logical scheduler must use the same scope key, while unrelated environments must use distinct keys.

## Add one job to an existing Web host

For a local demo with the workbench, reference only `Monica.JobScheduler.UI` directly. A Web executable without Razor files needs `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>` in its project. For scheduling alone use `Monica.JobScheduler` and omit the authorization and UI calls.

Merge the registration into the existing `AddMonica` callback. Keep existing routes, call `app.UseMonica()` once after building and `app.MapMonica()` once before running. Restrict this example to a local Development host. The environment name alone does not restrict network access.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;
using Monica.Modules;

builder.AddMonica(monica =>
{
    if (builder.Environment.IsDevelopment())
    {
        monica.AddJobScheduler().UseInMemoryStore().UseSchedulerScope("orders-dev");
        monica.AddAuthorization(auth => auth.For(JobSchedulerPermissions.View).AllowAnonymous());
        monica.AddJobSchedulerUI();
    }
});
```

Declare the job in the executable using the job namespaces above. Entry assembly discovery and `[JobConfig]` suffice. Leave the application model, role declarations and building block metadata out of this standalone setup.

```csharp
[JobConfig(JobName = "Heartbeat", CronSchedule = "*/30 * * * * *")]
public sealed class HeartbeatJob(ILogger<HeartbeatJob> logger) : RecurringJob
{
    public override Task ExecuteAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Heartbeat at {UtcTime:O}", DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
```

Check two successful runs at `/job-scheduler/executions` against the log. Keep operator actions protected. See the [workbench](scheduler-workbench.md) for authenticated access.

## Store selection and relational layout

- **`UseInMemoryStore()`** loses state on restart and cannot coordinate multiple hosts.
- **`UseEfCoreStore((_, db) => ...)`** (`Monica.JobScheduler.EfCore`) owns definition, policy, queue, lease, and history consistency across replicas. Apply `JobSchedulerDbContext` migrations before starting the host; no application UnitOfWork context is required. Production multi-replica deployments use PostgreSQL or an explicitly verified Vastbase/GaussDB provider (short read-committed transactions with native row locks); SQLite uses serializable fixture boundaries.
- **Custom store:** `UseStore<TStore>()` must satisfy the full `IJobSchedulerStore` contract, including store-authoritative `GrantedAtUtc`/`LeaseExpiresAtUtc` timestamps on execution lease grants and renewals.

A standalone host using `JobSchedulerDbContext` needs `ICachedServiceProvider`. Call `monica.AddDependencyInjection()` when no other module supplies it. The default `AuditPropertySetter` also needs a scoped `ICurrentUser`. Provide that identity or register your own `IAuditPropertySetter` as described in $monica-infra-persistence → `references/repositories.md`. With no audit identity the database can be created successfully while job registration fails. Verify a discovered definition after startup. See [durable workbench setup](scheduler-workbench.md#use-a-durable-store).

For relational schema placement, `JobSchedulerDbContext` maps all scheduler tables and `MonicaLeases` for the [common infrastructure table layout](../../monica-infra-persistence/references/infrastructure-table-layout.md). Apply `UseMonicaTableLayout` and a stable `UseMonicaMigrationHistory` key in both `UseEfCoreStore` and the design-time factory. When sharing the database with Outbox, assign one lease migration owner and configure `ModuleJobSchedulerEfCoreOption.LeaseTable` consistently (`ExcludeFromMigrations = true` on non-owners).

## Declare recurring and triggered jobs

`RecurringJob` and `TriggeredJob<TArgs>` have parameterless base constructors. Inject `ILogger<TConcreteJob>` only for application logs. During a scheduler attempt, `RecordExecutionLogAsync` appends selected milestones to that execution's stored history even when the job has no logger.

Use a six-field cron expression with seconds. The scheduler interprets it in `ModuleJobSchedulerOption.CronTimeZone` (local time by default) and persists occurrences in UTC.

```csharp
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;

[JobConfig(CronSchedule = "0 */5 * * * *", MaxConcurrency = 1)]
public sealed class WorkerRefreshOrders : RecurringJob
{
    public override Task ExecuteAsync(CancellationToken cancellationToken)
        => RecordExecutionLogAsync("Order refresh started", cancellationToken: cancellationToken);
}
```

Use JSON-serializable reference-type arguments for on-demand jobs. Enqueue them through `ITriggeredJobManager`.

```csharp
using Microsoft.Extensions.Logging;
using Monica.JobScheduler.Abstractions;

public sealed class RefreshOrderArgs
{
    public long OrderId { get; init; }
}

public sealed class JobRefreshOrder(ILogger<JobRefreshOrder> logger)
    : TriggeredJob<RefreshOrderArgs>
{
    public override Task ExecuteAsync(RefreshOrderArgs args, CancellationToken cancellationToken)
    {
        logger.LogInformation("Refreshing order {OrderId}", args.OrderId);
        return Task.CompletedTask;
    }
}
```

Inject `ITriggeredJobManager` and call `EnqueueAsync(new RefreshOrderArgs { OrderId = 42 }, cancellationToken: cancellationToken)`. The returned instance ID confirms admission only; inspect completion through [scheduler operations](scheduler-operations.md).

Key execution defaults and traps:
- Job instances are transient in a fresh DI scope per execution. Without `[JobConfig]` overrides, `MaxConcurrency` is `1`, `RetryCount` is `0`, and per-attempt timeout is 1 hour.
- At capacity, triggered work waits durably, while recurring occurrences record `Skipped` to prevent unbounded backlogs.
- Jobs default to **no automatic application UnitOfWork**. Default Shared Local API calls own fresh scopes per call; see [Shared and Independent API calls](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) when an atomic outer boundary is needed.
- New framework-created instance IDs use UUIDv7 (`D` format); reuse an accepted instance ID on retries rather than generating a new one.

## Ownership, manifests, and execution modes

Definitions, cursors, and gates are keyed by `(SchedulerScopeKey, OwnerKey, JobKey)`, where `JobKey` is the CLR full name. In a unified application model, `OwnerKey` defaults to the stable role ID unless `ApplicationRole.WorkloadOwner` specifies the scheduler owner; standalone hosts use `ModuleJobSchedulerOption.ProjectName`.

- **Manifest replacement fence:** replicas publishing the same owner must contribute the same complete declaration set. Changing an owner's manifest requires supplying its exact prior hash in `ModuleJobSchedulerOption.OwnerManifestReplacements[ownerKey]`; otherwise publication fails closed and workers with a mismatched hash receive no claims. Stop incompatible writers before authorizing replacement.
- **Manual mode (`Application:AutonomousWork = false`):** uses a fresh isolated in-memory store even when a relational store is configured. No automatic recurring scheduling, shared publication, shared claims, lease recovery, or cleanup runs; explicit run-now and triggers execute locally and discard history on restart.
- **Role faults and quarantine:** a startup fault suspends the affected owner before discovery without publishing an empty snapshot. Runtime quarantine stops new claims and relinquishes the owner's coordinator lease once active work settles, preserving healthy sibling owners and queued durable records.

## Coordinator leases and worker supervision

Automatic replicas elect one scheduling coordinator per `(scope, owner)` and one maintenance coordinator per scope via the [shared coordinator lease table](../../monica-infra-coordination/references/leases.md) (`MonicaLeases`), independent of ServiceDiscovery leadership. To offload duplicate-tolerant terminal-history pruning to a keyed lease store, set `HistoryCleanupLeaseStore = new LeaseStoreSelection(...)`; all replicas in the scope must switch together.

| Option | Default | Key constraint |
| --- | --- | --- |
| `ExecutionLeaseDuration` | 30 s | Must exceed renewal interval + cancellation grace + safety margin |
| `ExecutionLeaseRenewInterval` | 10 s | Renews only an unexpired attempt |
| `ExecutionLeaseSafetyMargin` | 2 s | Reserved before conservative store-clock expiry |
| `ExecutionCancellationGracePeriod` | 15 s | Includes user cancellation callbacks; capped by confirmed lease runway |
| `ExecutionLeaseRenewalTimeout` | 5 s | Prevents hung renewals from stalling supervision |
| `ExecutionFinalizationTimeout` | 30 s | Bounds completion/release; does **not** extend an expired execution lease |
| `ExecutionStoreDrainTimeout` | 30 s | Maximum cancellation-to-exit wait for store I/O before escalating |
| `ExecutionStoreRecoveryDelay` | 5 s | Backoff after timed-out store calls drain |
| `MaxConcurrentStoreOperations` | 8 | Per-process relational operation admission cap |
| `ReservedLeaseStoreOperations` | 2 | Reserved exclusively for renewal and finalization |
| `StoreOperationTimeout` | 5 s | One deadline per non-finalization request, including admission, reads, transactions and retries. If it expires during a later claim, the worker receives only previously committed grants. Caller cancellation still propagates. |

Critical failure semantics:
- **Uncooperative job code:** code that ignores cancellation holds its slot, pauses new admission, and triggers `StopApplication`; deployment orchestration must terminate the process.
- **Transient store timeouts:** pending drains set `LocalPlane.WorkerAdmissionPaused` and report `monica.job-scheduler` health as `Degraded` (HTTP 200) while scheduling stays healthy, then probe recovery automatically. Scheduling failure or exhausted drain budgets remain `Unhealthy`.
- **Telemetry:** subscribe to meters `Monica.JobScheduler.Worker` and `Monica.JobScheduler.Store` (`JobSchedulerStoreMetricNames`).

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Job never appears in catalog | Verify type-discovery scope, role activation (`Disabled` excludes the job), `UseSchedulerScope`, store selection, and whether a manifest hash mismatch blocked publication. |
| Queued job stays idle | Check `Application:AutonomousWork`, worker health (`monica.job-scheduler`), `WorkerAdmissionPaused`, owner manifest hash alignment, and coordinator lease state via [scheduler operations](scheduler-operations.md). |
