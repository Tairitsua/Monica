# JobScheduler Minimal

Minimal ASP.NET Core host for Monica JobScheduler plus the JobScheduler UI.

## Run

```bash
dotnet run --project examples/JobSchedulerMinimal/JobSchedulerMinimal.csproj
```

Open <http://127.0.0.1:5298/job-scheduler>.

Open the [execution ledger](http://127.0.0.1:5298/job-scheduler/executions) and refresh it after two runs. Compare the successful `Minimal heartbeat` records with the terminal timestamps, about 30 seconds apart.

The launch profile uses `Development`. The [web project](JobSchedulerMinimal.csproj) has no local `.razor` files and sets `RequiresAspNetWebAssets` to `true` to include the Blazor script. When adapting this example, enable the in-memory scheduler and dashboard only in development. Use the matching `Monica.JobScheduler.UI` package, preserve existing routes and reuse the host’s composition callback. The root redirect and project reference belong to this standalone sample.

## What It Registers

- one `builder.AddMonica(monica => ...)` host boundary
- one standalone JobScheduler using `UseInMemoryStore()` and an explicit scheduler scope; the host discovers, schedules, and executes its local jobs
- `monica.AddJobSchedulerUI()`
- web lifecycle: `app.UseMonica()` and `app.MapMonica()`

The app defines one recurring `MinimalHeartbeatJob` so the scheduler overview, catalog, and execution pages have a concrete job to display.

The in-memory store is for local development. With a durable production store, worker crash recovery is at-least-once: lease fencing protects scheduler state from stale workers, while job-owned side effects still need idempotency or transactional boundaries.
