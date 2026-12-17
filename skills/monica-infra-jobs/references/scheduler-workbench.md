# JobScheduler operator workbench

Reference `Monica.JobScheduler.UI` and register a scheduler store and scope. `AddJobSchedulerUI()` brings in the Console services and assets. The workbench works without `AddUIShell()`. Register the shell only when the host needs the shared navigation and layout. The web host calls `app.UseMonica()` and `app.MapMonica()`. For live worker instances, add `Monica.JobScheduler.ServiceDiscovery.UI`, configure ServiceDiscovery storage and call `monica.AddJobSchedulerServiceDiscoveryInsight()`. Grant `ServiceDiscovery.View` separately for the sensitive registry and election reads performed by that provider. Scheduler permissions alone do not admit those reads.

## Verify a local job

In Development, follow `examples/JobSchedulerMinimal`. Add `UseInMemoryStore()`, a distinct scheduler scope and `AddJobSchedulerUI()` to the host callback. For a host mounted below the site root, configure its path base before `UseMonica()`. Verify that the catalog, definition detail and return link keep the prefix and filters. A .NET 10 executable without local `.razor` files needs `RequiresAspNetWebAssets=true`.

Refresh `/job-scheduler/executions`. Match two successful `Minimal heartbeat` entries to logs about 30 seconds apart. Restarting clears in-memory history. For an unresponsive page, check `$monica-infra-ui` → `references/troubleshooting/static-assets.md`.

## Use a durable store

This standalone host uses the [EF Core scheduler store](scheduler.md) with Npgsql. Supply `builder`, `connectionString`, host authentication and both named ASP.NET Core policies. Apply the scheduler migrations before startup.

The example uses `CurrentUser` from `Monica.Authority` for repository auditing. Omit the explicit identity registration if Monica authentication, `AddApplication()` or your host already registers `ICurrentUser`. A host with its own `IAuditPropertySetter` can supply its own identity policy.

```csharp
using Microsoft.EntityFrameworkCore;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Services;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.AddMonica(monica =>
{
    monica.AddDependencyInjection();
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

Verify that the worker registers a definition, an operator can open its details and only an administrator can save policy changes. Reopen the definition after a host restart to check durability.

## Configuration and authorization

All routes require `JobSchedulerPermissions.View`. In this example, include administrators in the operator policy if they should also use the workbench. The [operator permissions](scheduler-operations.md#operator-permissions) apply independently to each action and target. A read-only demo can allow anonymous View and explicitly deny the remaining actions as in `examples/JobSchedulerMinimal`. The inspector keeps the state trajectory visible and omits arguments and messages without ViewSensitive. See $monica-infra-ui → `references/shell-and-access.md`.

| Option | Default | Behavior |
| --- | --- | --- |
| `DefaultPageSize` | 20 | Sets the initial catalog and execution page size. The cleanup inventory uses a fixed 20 rows per page. |
| `AutoRefreshInterval` | 5 s | Refreshes lightweight overview facts and active execution inspectors. Non-positive values disable polling. |
| `PulseRefreshInterval` | 30 s | Refreshes the overview pulse independently. Non-positive values disable automatic polling. |

## Routes and views

| Route | Purpose |
| --- | --- |
| `/job-scheduler` | Scope overview, bounded pulse, and review signals. Combine a name, key or owner filter such as `?q=invoice` with `&window=6h`. |
| `/job-scheduler/catalog` | Definition search, owner filters, schedule standing, and ordering within the loaded catalog. |
| `/job-scheduler/executions` | Server-paged execution ledger with selectable time field and sort direction. |
| `/job-scheduler/statistics` | Execution trends by time range, owner, and job. |
| `/job-scheduler/runtime` | Local readiness, coordinator evidence, and optional worker registrations. Use `?q=orders&freshness=stale` to narrow the owner table. |
| `/job-scheduler/jobs/{OwnerKey}/{JobKey}` and `/job-scheduler/catalog/{OwnerKey}/{JobKey}` | Both templates open `JobDefinitionDetailPage` for the same definition, schedule editor and policy overrides. Supply both keys when linking. The page has no primary route or menu entry. |
| `/job-scheduler/cleanup` | Scope-wide unpublished definition cleanup and owner retirement. |

Tab into the execution trajectory once. Left and Right move between intervals, Up and Down switch outcomes, Home and End move to the edges. Press Enter to zoom, or hold Shift while moving and follow the range link. The data table lists all intervals. On narrow screens, verify that rapid arrow keys keep focus visible before the server replies. The scheduler validates the selected range against the displayed distribution.

## Verify policy edits after a disconnection

Cancel a navigation prompt to keep the policy or Cron draft. The editor’s own Cancel button discards it. After reconnecting, review and re-enter each field marked as unsynchronized. Changing a different field cannot confirm an earlier edit.

If the circuit expires, copy the local values before reloading. If the browser lost the save response, reopen the same definition and compare the stored overrides and effective values with the intended change before deciding whether to submit again. The editor never retries a save during reconnection. A store exception can occur after commit, so an operator must not infer failure from the missing response.

## Verify the selected jobs

The catalog retains only visible, editable recurring jobs. Cleanup keeps up to 100 authorized selections across pages and filters. Review the complete preview before confirming.

Clicks from replaced results expire. Changing targets also invalidates pending batch actions, even at the same count. Wait for the new selection before trying again. An open confirmation keeps its original targets.

## Edit a policy

Open the definition from the catalog. The policy editor and the recurring schedule editor save separate changes. Both require `JobSchedulerPermissions.UpdatePolicy` on the exact target.

- Leave a numeric override blank to inherit its declared or scheduler default. Invalid or incomplete text blocks saving. Zero counts are valid for retries and retained records. Zero retained records disables count-based cleanup. Concurrency and retention days must be positive.
- Enter timeout in minutes with a decimal point. For example, `0.125` minutes means 7.5 seconds. Schedule boundaries use the configured scheduler timezone, independently of the display timezone.
- Wait for the last edit to validate before saving. A failed write preserves the draft. After a conflict, review the latest values and the retained edits before saving again.

## Reading workbench evidence accurately

The overview loads up to **500 definitions** and **12 recent executions**. Catalog filtering, sorting, totals and paging operate on at most 2,000 loaded definitions. A larger scope can have matching jobs outside this sample. The pulse samples up to 2,000 executions. Ordinary ledger pages hold at most 200 records. Use scope-wide execution counts for totals.

- **Local readiness vs scope ledger:** `Runtime` readiness reflects only the serving host's last successful local cycles; `Running` counts in the overview reflect the scope-wide durable ledger, including remote owners.
- **Owner freshness vs worker health:** `OwnerOnlineThreshold` (3× snapshot publication interval) classifies manifest publication freshness, not remote process liveness.
- **Optional registry insight:** `IJobSchedulerWorkerInsightProvider` (ServiceDiscovery) reports registered service heartbeats and registry leadership; it does not verify scheduler scope membership or replica capacity.
- **Manual mode:** `Runtime` shows `AutonomousWork = false` with the local in-memory store, and maintenance mutations on `/job-scheduler/cleanup` are disabled.
- **No durable audit log:** cleanup receipts live only in the current page session; correlate durable outcomes through structured facade logs and the execution ledger in [scheduler operations](scheduler-operations.md).
- **Cron descriptions:** the catalog and schedule tooltip describe the Cronos-validated expression directly, including macros, wrap-around ranges, and the logical AND of restricted day fields. Descriptions use Simplified Chinese for Chinese cultures and English otherwise. The schedule editor still validates its explicit five- or six-field format; the runtime occurrence preview remains authoritative.
