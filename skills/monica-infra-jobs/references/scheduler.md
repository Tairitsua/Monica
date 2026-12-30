# JobScheduler

Register `AddJobScheduler()`, select a store, and provide a scope key inside `builder.AddMonica(...)`. The module automatically registers its HostedService and HealthCheck dependencies and discovers concrete `IJob` and `IJob<TArgs>` types in the host's type-discovery scope.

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
public sealed class HeartbeatJob(ILogger<HeartbeatJob> logger) : IJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Heartbeat at {UtcTime:O}", DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
```

Check two successful runs at `/jobs/executions` against the log. Keep operator actions protected. See the [workbench](scheduler-workbench.md) for authenticated access.

## Store selection and relational layout

Chain `UseSchedulerScope(scopeKey)` after either store. The scope defaults to `Deployment:Scope`. Use the same key across replicas of one logical scheduler and distinct keys for unrelated environments.

- **`UseInMemoryStore()`** loses state on restart and cannot coordinate multiple hosts.
- **`UseEfCoreStore((_, db) => ...)`** (`Monica.JobScheduler.EfCore`) owns definition, policy, queue, lease, and history consistency across replicas. Apply `JobSchedulerDbContext` migrations before starting the host; no application UnitOfWork context is required. Production multi-replica deployments use PostgreSQL or an explicitly verified Vastbase/GaussDB provider (short read-committed transactions with native row locks); SQLite uses serializable fixture boundaries.
- **`UseStore<TStore>()`** registers a custom `IJobSchedulerStore`. Use store time for grants, renewals and schedule windows. `GetScheduleWindowAsync` returns ordered `RecurringOccurrenceMaterialization.Create(key, version, occurrence)` requests and a check time. Recheck immediately after a full batch. Read policy under lock. Return `JobExecutionSummary` in lists and scope-wide `JobQueueCounts` for the overview.

For a standalone host using `JobSchedulerDbContext`, verify a discovered definition after startup. See [durable workbench setup](scheduler-workbench.md#use-a-durable-store).

For relational schema placement, `JobSchedulerDbContext` maps all scheduler tables and `MonicaLeases` for the [common infrastructure table layout](../../monica-infra-persistence/references/infrastructure-table-layout.md). Apply `UseMonicaTableLayout` and a stable `UseMonicaMigrationHistory` key in both `UseEfCoreStore` and the design-time factory. When multiple contexts map the lease table, assign one lease migration owner and configure `ModuleJobSchedulerEfCoreOption.LeaseTable` consistently (`ExcludeFromMigrations = true` on non-owners).

## Declare recurring and triggered jobs

Implement exactly one of `IJob` and `IJob<TArgs>`. A parameterless job with `JobConfig.CronSchedule` is recurring. Omit the schedule to enqueue it on demand. Only triggered jobs accept arguments. The job key defaults to the full CLR type name. Set `JobConfig.JobKey` to keep a durable identity across renames.

Inject `IJobExecutionContext` in the attempt scope for the durable instance ID and fenced history writes. Finish cleanup before returning and do not retain the context beyond the attempt. For a scoped test without scheduling or durable writes, see `$monica-application-unit-testing` → `references/templates.md#recurring-jobs`.

Use a six-field cron expression with seconds. The scheduler interprets it in `ModuleJobSchedulerOption.CronTimeZone` (local time by default) and persists occurrences in UTC.

```csharp
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;

[JobConfig(CronSchedule = "0 */5 * * * *", MaxConcurrency = 1)]
public sealed class WorkerRefreshOrders(IJobExecutionContext attempt) : IJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken)
        => attempt.RecordExecutionLogAsync("Order refresh started", cancellationToken: cancellationToken);
}
```

Use JSON-serializable reference types for arguments. Several jobs can share an argument type because the caller selects the job explicitly.

```csharp
using Microsoft.Extensions.Logging;
using Monica.JobScheduler.Abstractions;

public sealed class RefreshOrderArgs
{
    public long OrderId { get; init; }
}

public sealed class JobRefreshOrder(ILogger<JobRefreshOrder> logger)
    : IJob<RefreshOrderArgs>
{
    public Task ExecuteAsync(RefreshOrderArgs args, CancellationToken cancellationToken)
    {
        logger.LogInformation("Refreshing order {OrderId}", args.OrderId);
        return Task.CompletedTask;
    }
}
```

Inject `IJobManager` and call `EnqueueAsync<JobRefreshOrder, RefreshOrderArgs>(new RefreshOrderArgs { OrderId = 42 }, cancellationToken: cancellationToken)`. For a parameterless on-demand job, call `EnqueueAsync<TJob>()`. The returned ID confirms admission. Check completion through [scheduler operations](scheduler-operations.md).

Key execution defaults and traps:
- Job instances are transient in a fresh DI scope per execution. Without `[JobConfig]` overrides, `MaxConcurrency` is `1`, `RetryCount` is `0`, and per-attempt timeout is 1 hour.
- At capacity, triggered work waits durably. A full recurring job advances its cursor, increments `SkippedCount` and updates `LastSkippedAtUtc` without creating an execution or history entry.
- Recurring and triggered jobs default to `ExecutionTransactionMode.Inherit`. Without an owner, each Shared local API call runs in a fresh scope. See [Shared and Independent API calls](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) when an atomic outer boundary is needed.
- New framework-created instance IDs use UUIDv7 (`D` format); reuse an accepted instance ID on retries rather than generating a new one.

### Commit application writes in one attempt

Register `OrdersDbContext` with `AddRepository().AddDbContext`. If the scoped `OrderHolds` service stages writes, declare the [transaction](../../monica-infra-persistence/references/transactions.md) on `ExecuteAsync`.

```csharp
using Monica.Core.Execution;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;

[JobConfig(JobName = "Expire order holds", CronSchedule = "0 * * * * *")]
public sealed class ExpireOrderHolds(OrderHolds holds) : IJob
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(OrdersDbContext)])]
    public Task ExecuteAsync(CancellationToken cancellationToken)
        => holds.ExpireDueAsync(cancellationToken);
}
```

Normal return commits. An escaping exception rolls back. Keep writes idempotent because the scheduler records completion separately.

## Ownership, manifests, and execution modes

The four tables are `JobSchedulerOwners` (accepted revision), `JobDefinitions` (policy, capacity, cursor per scope, owner and key), `JobExecutions` (immutable templates) and `JobExecutionHistory` (evidence). `MonicaLeases` is shared infrastructure.

- Stop old writers for schema migration. Copy concurrency limits and cursors before dropping their tables. Preserve overrides, executions and history.
- Each active owner publishes its complete snapshot on startup and retries failures independently. Empty snapshots withdraw all jobs. Publication preserves operator policy and queued templates.
- For rolling releases, increase `PublicationRevision` on each deployment, including rollback. Older or missing revisions cannot replace a versioned catalog. Reusing a revision requires identical declarations. For unversioned deployments, drain incompatible writers first.
- Workers match owner, key, kind and argument identity before limiting claims. Typed producers reject changed argument contracts. Drain incompatible payloads before removing handlers.
- **Manual mode (`Application:AutonomousWork = false`)** runs explicit triggers and run-now requests in a fresh in-memory store. No shared access, automatic scheduling, recovery or cleanup. Restart discards history.
- **Deployment placement** selects durable owners for the host lifetime. Owners assigned elsewhere keep their published definitions and queued executions. Health summaries never change the selected owners or interrupt lease settlement.

## Coordinator leases and worker supervision

One probe checks all local owners. Idle claims back off with jitter from 250 ms to `WorkerPollInterval` (5 s). Local enqueue and completion wake workers. Scheduling wakes at the next occurrence or `SchedulingPollInterval` (5 s), whichever comes first. Time spent processing the window consumes the remaining delay to the next occurrence.

Each replica can advance a due cursor. One transaction validates version, occurrence and capacity, advances the cursor and enqueues or counts a skip. Claims lock the job before counting running attempts in a second statement. A locked execution is skipped during a claim. Renewals and outcomes lock only the execution. Renewals evaluate expiry after taking the lock. One maintenance lease per scope limits duplicate scans. PostgreSQL and Vastbase recover expired executions in one bounded transaction, skipping locked rows before applying the limit. `HistoryCleanupLeaseStore` optionally selects another lease store for history scans.

| Option | Default | Meaning |
| --- | --- | --- |
| `WorkerConcurrency` | 4 | Physical attempts per process, including unfinished cleanup |
| `ExecutionLeaseDuration` | 45 s | Renew every third of the duration. Reserve two seconds for lease safety. |
| `ExecutionFinalizationTimeout` | 30 s | Deadline for recording an outcome or releasing an attempt |
| `StoreOperationTimeout` | 5 s | Includes admission and retries. Must fit inside a renewal interval. |
| `MaxConcurrentStoreOperations` | 8 | Maximum concurrent relational calls per process |
| `ReservedLeaseStoreOperations` | 2 | Capacity reserved for renewals and settlement |
| `MaxLeaseLossesBeforeFailure` | 5 | Repeated lost attempts eventually consume the failure budget |

## Readiness and failure handling

- Pass the caller's token to EF Core store operations. When the caller cancels and the provider reports the linked deadline token, the store restores the caller's token on `OperationCanceledException`. A store deadline can also expire independently. Check both the caller's cancellation status and the exception token before treating cancellation as normal shutdown.
- Operator cancellation, attempt timeout and host stop request cooperative cancellation. When an in-flight renewal succeeds after a timeout, the worker immediately reports the timeout. A live attempt continues renewing until business code and cancellation callbacks return, ownership expires or the host deadline arrives. Set `HostOptions.ShutdownTimeout` to cover cleanup and settlement within the container grace period.
- Expired grants are never revived by late responses. A stopped worker releases cooperative cancellation for redelivery. Durable operator cancellation takes precedence. Recovery charges a business timeout only when a worker recorded that timeout. Unobserved downtime counts as lease loss. Use idempotent side effects because a process can die after an external write and before settlement.
- Check `LocalPlane.BlockedSlots` and `monica.job-scheduler` health. Blocked slots degrade health. If all are blocked the check is unhealthy. Ordinary saturation stays healthy. Workers never terminate the host.
- Collect `Monica.JobScheduler.Worker` and `Monica.JobScheduler.Store` meters. Track `monica.jobscheduler.occurrences.skipped` for time-window capacity skips. The catalog shows lifetime totals since tracking began.

## Offer scheduler actions to an agent

With the scheduler registered, [select framework tools](../../monica-infra-ai/references/tool-publication.md) using `tools.IncludeFrameworkTools(JobSchedulerPermissions.Group)` or restrict selection to `p => p.Name == JobSchedulerPermissions.View`. The `jobs` source uses the existing facade. Trigger and cancellation retain the original scope, job and caller checks. Use `jobs_query_executions` to verify a read-only connection.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Missing job | Check discovery, role activation, scheduler scope and publication revision. |
| Queue stays idle | Check local handlers, template compatibility, blocked slots and per-job running counts. |
| Delayed recurring work | Check effective cron, suspension, next occurrence and capacity skips. |
| Repeated loss | Compare provider latency with renewal deadlines. Check shutdown grace and cancellation cleanup. |
