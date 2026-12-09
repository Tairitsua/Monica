# JobScheduler operator workbench

Reference `Monica.JobScheduler.UI` for the workbench. To display live worker instances, the host also selects `Monica.JobScheduler.ServiceDiscovery.UI` and calls `AddJobSchedulerServiceDiscoveryInsight()`.

`monica.AddJobSchedulerUI()` adds the built-in operational workspace and brings JobScheduler, Shell, and Localization dependencies. The host still requires an explicit scheduler store and scope, plus `app.UseMonica()` and `app.MapMonica()`.

```csharp
builder.AddMonica(monica =>
{
    monica.AddJobScheduler()
        .UseEfCoreStore((_, db) => db.UseNpgsql(connectionString))
        .UseSchedulerScope("orders-prod");
    monica.AddJobSchedulerUI(options =>
    {
        options.DefinitionMaintenanceAuthorizationPolicy = "SchedulerAdmin";
    });
});
```

## Configuration and authorization

| Option | Default | Behavior |
| --- | --- | --- |
| `OperationalPageAccess.AuthorizationPolicy` | Allowed in Development; denied outside Development unless set | Governs read and standard operational actions across the workspace; see `$monica-infra-ui` (`references/shell-and-access.md`). |
| `DefinitionMaintenanceAuthorizationPolicy` | `null` (inherits operational access) | Optional stricter policy for definition cleanup and owner retirement previews/mutations; denial leaves `/job-scheduler/cleanup` read-only. |
| `AutoRefreshInterval` | 5 s | Polling cadence for lightweight overview facts and active execution inspectors; non-positive disables polling. |
| `PulseRefreshInterval` | 30 s | Separate polling cadence for the bounded overview pulse sample. |

## Routes and views

| Route | Purpose |
| --- | --- |
| `/job-scheduler` | Scope overview, bounded pulse, and review signals. |
| `/job-scheduler/jobs/{OwnerKey}/{JobKey}` | Single-definition dossier (schedule editor and policy overrides). |
| `/job-scheduler/cleanup` | Scope-wide unpublished definition cleanup and owner retirement. |

## Reading workbench evidence accurately

- **Bounded views vs scope totals:** the catalog and overview pulse cap loaded samples at 2,000 records (and ordinary ledger pages at 200). Treat standing/pulse review signals as investigation hints, not complete lifetime failure counts.
- **Local readiness vs scope ledger:** `Runtime` readiness reflects only the serving host's last successful local cycles; `Running` counts in the overview reflect the scope-wide durable ledger, including remote owners.
- **Owner freshness vs worker health:** `OwnerOnlineThreshold` (3× snapshot publication interval) classifies manifest publication freshness, not remote process liveness.
- **Optional registry insight:** `IJobSchedulerWorkerInsightProvider` (ServiceDiscovery) reports registered service heartbeats and registry leadership; it does not verify scheduler scope membership or replica capacity.
- **Manual mode:** `Runtime` shows `AutonomousWork = false` with the local in-memory store, and maintenance mutations on `/job-scheduler/cleanup` are disabled.
- **No durable audit log:** cleanup receipts live only in the current page session; correlate durable outcomes through structured facade logs and the execution ledger in [scheduler operations](scheduler-operations.md).
- **Cron descriptions:** the catalog and schedule tooltip describe the Cronos-validated expression directly, including macros, wrap-around ranges, and the logical AND of restricted day fields. Descriptions use Simplified Chinese for Chinese cultures and English otherwise. The schedule editor still validates its explicit five- or six-field format; the runtime occurrence preview remains authoritative.
