# JobScheduler

Register `AddJobScheduler()`, select a store, and provide a scope key inside `builder.AddMonica(...)`. The module automatically registers its HostedService and HealthCheck dependencies and discovers concrete `RecurringJob` and `TriggeredJob<TArgs>` types in the host's type-discovery scope.

For a worker without HTTP, use a [Generic Host](../../monica-infra-hosting/references/host-composition.md#start-with-the-host-boundary). Start with `Host.CreateApplicationBuilder(args)`, register the scheduler and the job's dependencies, then call `await builder.Build().RunAsync()`. A job with an explicit write context needs no web server or application model.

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

Place this job in the executable. Entry assembly discovery and `[JobConfig]` suffice without an application model or building block metadata.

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

Chain `UseSchedulerScope(scopeKey)` after either store. The scope defaults to `Deployment:Scope`. Use the same key across replicas of one logical scheduler and distinct keys for unrelated environments.

- **`UseInMemoryStore()`** loses state on restart and cannot coordinate multiple hosts.
- **`UseEfCoreStore((_, db) => ...)`** (`Monica.JobScheduler.EfCore`) owns definition, policy, queue, lease, and history consistency across replicas. Apply `JobSchedulerDbContext` migrations before starting the host; no application UnitOfWork context is required. Production multi-replica deployments use PostgreSQL or an explicitly verified Vastbase/GaussDB provider (short read-committed transactions with native row locks); SQLite uses serializable fixture boundaries.
- **Custom store:** `UseStore<TStore>()` must satisfy the full `IJobSchedulerStore` contract, including store-authoritative `GrantedAtUtc`/`LeaseExpiresAtUtc` timestamps on execution lease grants and renewals.

For a standalone host using `JobSchedulerDbContext`, verify a discovered definition after startup. See [durable workbench setup](scheduler-workbench.md#use-a-durable-store).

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
- Recurring and triggered jobs default to `ExecutionTransactionMode.Inherit`. Without an owner, each Shared local API call runs in a fresh scope. See [Shared and Independent API calls](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) when an atomic outer boundary is needed.
- New framework-created instance IDs use UUIDv7 (`D` format); reuse an accepted instance ID on retries rather than generating a new one.

### Commit application writes in one attempt

Register `OrdersDbContext` with `AddRepositoryDbContext`. If the scoped `OrderHolds` service stages writes, declare the [transaction](../../monica-infra-persistence/references/transactions.md) on `ExecuteAsync`.

```csharp
using Monica.Core.Execution;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;

[JobConfig(JobName = "Expire order holds", CronSchedule = "0 * * * * *")]
public sealed class ExpireOrderHolds(OrderHolds holds) : RecurringJob
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(OrdersDbContext)])]
    public override Task ExecuteAsync(CancellationToken cancellationToken)
        => holds.ExpireDueAsync(cancellationToken);
}
```

Normal return commits. An escaping exception rolls back. Keep writes idempotent because the scheduler records completion separately.

## Ownership, manifests, and execution modes

Definitions, cursors, and gates are keyed by `(SchedulerScopeKey, OwnerKey, JobKey)`, where `JobKey` is the CLR full name. In a unified application model, `OwnerKey` defaults to the stable role ID unless `ApplicationRole.WorkloadOwner` specifies the scheduler owner; standalone hosts use `ModuleJobSchedulerOption.ProjectName`.

- The coordinator atomically publishes its owner's complete definitions, concurrency limits and cursors. Identical snapshots refresh the heartbeat. Empty snapshots mark all previous definitions absent.
- Drain incompatible replicas before switching. Old coordinators can republish older declarations. Workers require matching manifest hashes. Change job identity for incompatible arguments.
- Raising `MaxConcurrency` from 1 to 2 preserves queued templates, overdue occurrences and operator overrides. Changed or resumed schedules start prospectively.
- **Manual mode (`Application:AutonomousWork = false`):** uses a fresh isolated in-memory store even when a relational store is configured. No automatic recurring scheduling, shared publication, shared claims, lease recovery, or cleanup runs; explicit run-now and triggers execute locally and discard history on restart.
- **Role faults and quarantine:** a startup fault suspends the affected owner before discovery without publishing an empty snapshot. Runtime quarantine stops new claims and relinquishes the owner's coordinator lease once active work settles, preserving healthy sibling owners and queued durable records.

## Coordinator leases and worker supervision

Automatic replicas elect one scheduling coordinator per `(scope, owner)` and one maintenance coordinator per scope via the [shared coordinator lease table](../../monica-infra-coordination/references/leases.md) (`MonicaLeases`), independent of ServiceDiscovery leadership. To offload duplicate-tolerant terminal-history pruning to a keyed lease store, set `HistoryCleanupLeaseStore = new LeaseStoreSelection(...)`; all replicas in the scope must switch together.

| Option | Default | Key constraint |
| --- | --- | --- |
| `ExecutionLeaseDuration` | 45 s | Must exceed both `2 × ExecutionLeaseRenewInterval + StoreOperationTimeout + ExecutionCancellationGracePeriod + 2 s` and `WorkerShutdownGracePeriod` |
| `ExecutionLeaseRenewInterval` | 10 s | Measured between request starts |
| `ExecutionCancellationGracePeriod` | 15 s | Includes cancellation callbacks, capped by remaining lease time |
| `ExecutionFinalizationTimeout` | 30 s | Bounds completion/release; does **not** extend an expired execution lease |
| `ExecutionStoreDrainTimeout` | 30 s | Maximum cancellation-to-exit wait for store I/O before escalating |
| `ExecutionStoreRecoveryDelay` | 5 s | Backoff after timed-out store calls drain |
| `MaxConcurrentStoreOperations` | 8 | Per-process relational operation admission cap |
| `ReservedLeaseStoreOperations` | 2 | Reserved exclusively for renewal and finalization |
| `StoreOperationTimeout` | 5 s | Must not exceed the renewal interval. Covers admission, reads, transactions and retries, including renewals. A claim timeout returns grants already committed. Caller cancellation propagates. |

The worker counts the store grant from the local monotonic request start. It releases claims that miss or cannot fit the first renewal. With defaults, a claim sent at 0 s and received at 4 s renews at 10 s. After timeout at 15 s, retry at 20 s waits for prior I/O and callbacks to exit. Without confirmation, cancellation starts at 28 s. Late success cannot extend ownership. Confirmed loss stops execution.

## Readiness and failure handling

- Scheduling continues across owners. Partial owner failure or history cleanup failure reports `Degraded` and preserves readiness. Failure of all eligible owners or lease recovery reports `Unhealthy`.
- **Uncooperative job code:** code that ignores cancellation holds its slot, pauses new admission, and triggers `StopApplication`; deployment orchestration must terminate the process.
- **Transient store timeouts:** pending drains set `LocalPlane.WorkerAdmissionPaused` and report `monica.job-scheduler` health as `Degraded` (HTTP 200) while scheduling stays healthy, then probe recovery automatically. Scheduling failure or exhausted drain budgets remain `Unhealthy`.
- **Telemetry:** subscribe to meters `Monica.JobScheduler.Worker` and `Monica.JobScheduler.Store` (`JobSchedulerStoreMetricNames`).

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Job never appears in catalog | Verify type-discovery scope, role activation (`Disabled` excludes the job), `UseSchedulerScope`, store selection, and the coordinator's latest publication error for that owner. |
| Queued job stays idle | Check `Application:AutonomousWork`, worker health (`monica.job-scheduler`), `WorkerAdmissionPaused`, owner manifest hash alignment, and coordinator lease state via [scheduler operations](scheduler-operations.md). |
