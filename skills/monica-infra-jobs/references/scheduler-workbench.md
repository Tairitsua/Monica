# JobScheduler operator workbench

Reference `Monica.JobScheduler.UI`. Select a [scheduler store and scope](scheduler.md), then call `monica.AddJobSchedulerUI()` for Console. Add `AddUIShell()` for shared navigation if needed. Configure any path base before `app.UseMonica()`, then call `app.MapMonica()`. Executables without local Razor files need `RequiresAspNetWebAssets=true`.

When configuring Console shortcuts, import `Monica.UI.Routing`. Use `WorkbenchRoutes.Jobs` for the scheduler overview and `WorkbenchRoutes.JobExecutions` to open the execution register directly.

## Verify a local job

See `examples/JobSchedulerMinimal` for `UseInMemoryStore()` with a distinct scope and read-only access. Check `/jobs/executions` for the heartbeat. Restart clears in-memory history. If the page is unresponsive, check `$monica-infra-ui` → `references/troubleshooting/static-assets.md`.

If manual trigger is unavailable, check the selected job in the catalog or its details. The workbench checks `JobScheduler.Trigger` with that job’s `JobAuthorizationResource`. A `DemoReadOnly` denial identifies the read-only example. Other denials offer a copyable message for the service owner. Opening the catalog requires `JobScheduler.View` and grants no additional operations.

## Use a durable store

Supply `builder`, the Npgsql connection string, authentication and both named ASP.NET Core policies. Apply scheduler migrations before startup.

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

Every route requires `JobSchedulerPermissions.View`. Include administrators in the operator policy if they need access. Arguments and messages require `ViewSensitive`. Check [operator permissions](scheduler-operations.md#operator-permissions) per action and target.

`DefaultPageSize` defaults to 20. `AutoRefreshInterval` defaults to 5 seconds for overview facts and active inspectors. `PulseRefreshInterval` defaults to 30 seconds. Non-positive intervals disable the corresponding polling.

## Routes and views

| Route | Purpose |
| --- | --- |
| `/jobs` | Scope overview and sampled pulse. |
| `/jobs/catalog` | Search definitions by owner, standing or schedule. Link to paused definitions with `/jobs/catalog?paused=true`. Add `owner` to narrow the selection to one exact owner key. |
| `/jobs/executions` | Server-paged execution ledger with selectable time field and sort direction. |
| `/jobs/statistics` | Execution trends by time range, owner, and job. |
| `/jobs/runtime` | Local readiness, coordinators and optional worker registrations. |
| `/jobs/catalog/{OwnerKey}/{JobKey}` | Definition details and editors. Escape each key separately. |
| `/jobs/cleanup` | Scope-wide unpublished definition cleanup and owner retirement. |

## Verify policy edits after a disconnection

Re-enter each unsynchronized field after reconnecting. Canceling navigation preserves drafts. Cancel in the editor discards them.

If the circuit expires, copy local values before reloading. A store failure or lost response can follow a committed save. The editor never retries automatically. Reopen the definition and compare stored and effective values before resubmitting.

## Verify the selected jobs

The catalog retains only visible, editable recurring jobs. Cleanup keeps up to 100 authorized selections across pages and filters. Review the complete preview before confirming.

Review changed targets again, even when the selection count stays the same. An open confirmation retains its original targets.

## Edit a policy

Save policy and schedule changes separately. Both require `JobSchedulerPermissions.UpdatePolicy` on the target.

- Blank numeric overrides inherit defaults. Zero is valid for retries and retained records. Zero retained records disables count-based cleanup. Concurrency and retention days must be positive.
- Timeouts use decimal minutes. Validate five- or six-field schedules against the occurrence preview in the scheduler timezone. The display timezone can differ.
- Failed saves preserve editor drafts. A pause or resume conflict in the catalog reloads the current page without retrying the action. Review the latest policy before trying again.

## Reading workbench evidence accurately

The `jobs.executions` destination takes an owner, job, states, search text, absolute half-open bounds and an optional `instanceId`. A detail link confirms the loaded execution or reports the missing record. A retained summary does not include exception text.

When the host registers the embedded Assistant (`$monica-infra-ai` → `references/assistant.md`), **Ask assistant** in an execution detail prepares a question with the exact instance ID. Inspect a returned execution citation to reopen that record in the ledger. For numeric execution states and origins, use the mappings on the published tools. For an immediate run, distinguish the new admission receipt from a subsequent execution result. The scheduler's permissions and the host's tool selection still apply.

Overview returns up to 500 definitions. `JobSchedulerOverview.TotalDefinitionCount` includes unpublished definitions. `Queue.Queued` and `Queue.Running` cover the scope. Read the ledger with `QueryExecutionsAsync`. Pulse samples up to 2,000 executions and shows partial definition coverage beside the attention count. A truncated sample hides the navigation badge.

Catalog filters and totals cover at most 2,000 definitions. Ledger pages hold at most 200 rows.

- Readiness reflects local cycles. Check the blocked slot count when a worker degrades. Compare the local publication revision with the accepted revision in each owner’s publication details when troubleshooting a rollout. Running counts include remote owners. Publication timestamps show when startup declarations were checked. Use service discovery to assess replica health.
- The schedule panel shows lifetime capacity skips. Pulse counts loaded jobs whose most recent capacity skip falls in the selected window, once per job. Only historical skips appear in execution charts. The statistics page counts scheduled runs that finished in the window after starting, including cancellations after dispatch.
- For registry heartbeats, reference `Monica.JobScheduler.ServiceDiscovery.UI`, configure ServiceDiscovery storage, call `AddJobSchedulerServiceDiscoveryInsight()` and grant `ServiceDiscovery.View`. Heartbeats cannot confirm scheduler membership or capacity.
- Manual mode uses local memory and disables cleanup mutations. Cleanup receipts last for the visit. Check structured facade logs and the execution ledger for durable outcomes.
