# JobScheduler Minimal

Minimal ASP.NET Core host for Monica JobScheduler plus the JobScheduler UI.

## Run

```bash
dotnet run --project examples/JobSchedulerMinimal/JobSchedulerMinimal.csproj
```

Open <http://127.0.0.1:5298/job-scheduler>. This public demo grants only `JobSchedulerPermissions.View`. The six sensitive or mutating permissions use `Deny("DemoReadOnly")`. The ledger shows state changes while arguments and diagnostic messages remain hidden.

For a private operator host, replace the explicit denials with the appropriate authenticated policies. Grant `Trigger` to run the sample report, `Cancel` to cancel work, and `UpdatePolicy` to change schedules. Grant `ViewSensitive`, `RemoveDefinition` and `RetireOwner` separately to trusted operators. Removing definitions with queued cancellation also requires `Cancel`.

Open the [execution ledger](http://127.0.0.1:5298/job-scheduler/executions) and refresh it after two runs. Compare the successful `Minimal heartbeat` records with the terminal timestamps, about 30 seconds apart.

The launch profile uses `Development`. The [web project](JobSchedulerMinimal.csproj) has no local `.razor` files and sets `RequiresAspNetWebAssets` to `true` to include the Blazor script. When adapting this example, enable the in-memory scheduler and dashboard only in development. Use the matching `Monica.JobScheduler.UI` package, preserve existing routes and reuse the host’s composition callback. The root redirect and project reference belong to this standalone sample.

## What It Registers

- one `builder.AddMonica(monica => ...)` host boundary
- one standalone JobScheduler using `UseInMemoryStore()` and an explicit scheduler scope; the host discovers, schedules, and executes its local jobs
- `monica.AddJobSchedulerUI()`
- web lifecycle: `app.UseMonica()` and `app.MapMonica()`

The recurring `MinimalHeartbeatJob` produces execution history. The on-demand `GenerateSampleReportJob` appears in the catalog and accepts JSON arguments when a host grants `Trigger`.

The in-memory store is for local development. With a durable production store, worker crash recovery is at-least-once: lease fencing protects scheduler state from stale workers, while job-owned side effects still need idempotency or transactional boundaries.
