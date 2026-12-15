# JobScheduler operator workbench

Reference `Monica.JobScheduler.UI` and register a scheduler store and scope. The web host calls `app.UseMonica()` and `app.MapMonica()`. For live worker instances, add `Monica.JobScheduler.ServiceDiscovery.UI`, configure ServiceDiscovery storage and call `monica.AddJobSchedulerServiceDiscoveryInsight()`. Grant `ServiceDiscovery.View` separately for the sensitive registry and election reads performed by that provider. Scheduler permissions alone do not admit those reads.

## Verify a local job

In Development, follow `examples/JobSchedulerMinimal`. Add `UseInMemoryStore()`, a distinct scheduler scope and `AddJobSchedulerUI()` to the host callback. Preserve existing routes. A .NET 10 executable without local `.razor` files needs `RequiresAspNetWebAssets=true`.

Refresh `/job-scheduler/executions`. Match two successful `Minimal heartbeat` entries to logs about 30 seconds apart. Restarting clears in-memory history. For an unresponsive page, check `$monica-infra-ui` → `references/troubleshooting/static-assets.md`.

## Use a durable store

This example uses the [EF Core scheduler store](scheduler.md) with Npgsql. Supply `builder`, `connectionString` and both named ASP.NET Core policies.

```csharp
using Microsoft.EntityFrameworkCore;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

builder.AddMonica(monica =>
{
    monica.AddJobScheduler()
        .UseEfCoreStore((_, db) => db.UseNpgsql(connectionString))
        .UseSchedulerScope("orders-prod");
    monica.AddJobSchedulerUI();
    monica.AddAuthorization(auth =>
    {
        auth.For(JobSchedulerPermissions.View, JobSchedulerPermissions.Trigger,
            JobSchedulerPermissions.Cancel).RequirePolicy("SchedulerOperator");
        auth.For(JobSchedulerPermissions.ViewSensitive, JobSchedulerPermissions.UpdatePolicy,
            JobSchedulerPermissions.RemoveDefinition, JobSchedulerPermissions.RetireOwner)
            .RequirePolicy("SchedulerAdmin");
    });
});
```

## Configuration and authorization

All routes require `JobSchedulerPermissions.View`. In this example, include administrators in the operator policy if they should also use the workbench. The [operator permissions](scheduler-operations.md#operator-permissions) apply independently to each action and target. A read-only demo can allow anonymous View and explicitly deny the remaining actions as in `examples/JobSchedulerMinimal`. The inspector keeps the state trajectory visible and omits arguments and messages without ViewSensitive. See $monica-infra-ui → `references/shell-and-access.md`.

| Option | Default | Behavior |
| --- | --- | --- |
| `AutoRefreshInterval` | 5 s | Refreshes lightweight overview facts and active execution inspectors. Non-positive values disable polling. |
| `PulseRefreshInterval` | 30 s | Refreshes the overview pulse independently. Non-positive values disable automatic polling. |

## Routes and views

| Route | Purpose |
| --- | --- |
| `/job-scheduler` | Scope overview, bounded pulse, and review signals. |
| `/job-scheduler/jobs/{OwnerKey}/{JobKey}` | Single-definition dossier (schedule editor and policy overrides). |
| `/job-scheduler/cleanup` | Scope-wide unpublished definition cleanup and owner retirement. |

## Reading workbench evidence accurately

The overview loads up to **500 definitions** and **12 recent executions**. The catalog loads up to 2,000 definitions for its summaries. The pulse samples up to 2,000 executions. Ordinary ledger pages hold at most 200 records. Use scope-wide execution counts for totals.

- **Local readiness vs scope ledger:** `Runtime` readiness reflects only the serving host's last successful local cycles; `Running` counts in the overview reflect the scope-wide durable ledger, including remote owners.
- **Owner freshness vs worker health:** `OwnerOnlineThreshold` (3× snapshot publication interval) classifies manifest publication freshness, not remote process liveness.
- **Optional registry insight:** `IJobSchedulerWorkerInsightProvider` (ServiceDiscovery) reports registered service heartbeats and registry leadership; it does not verify scheduler scope membership or replica capacity.
- **Manual mode:** `Runtime` shows `AutonomousWork = false` with the local in-memory store, and maintenance mutations on `/job-scheduler/cleanup` are disabled.
- **No durable audit log:** cleanup receipts live only in the current page session; correlate durable outcomes through structured facade logs and the execution ledger in [scheduler operations](scheduler-operations.md).
- **Cron descriptions:** the catalog and schedule tooltip describe the Cronos-validated expression directly, including macros, wrap-around ranges, and the logical AND of restricted day fields. Descriptions use Simplified Chinese for Chinese cultures and English otherwise. The schedule editor still validates its explicit five- or six-field format; the runtime occurrence preview remains authoritative.
