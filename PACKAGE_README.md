# Monica

**Architecture agents can follow. Systems humans can inspect.**

Monica is an agent-governed application architecture for observable .NET backends. Its packages provide host-scoped module composition, typed DDD Building Blocks, infrastructure adapters, operational dashboards, and runtime diagnostics.

## Install

Install only the capabilities the host uses:

```bash
dotnet add package Monica.BuildingBlocks --prerelease
dotnet add package Monica.JobScheduler --prerelease
dotnet add package Monica.JobScheduler.UI --prerelease
```

## Compose one host

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

var builder = WebApplication.CreateBuilder(args);

builder.AddMonica(monica =>
{
    monica.ConfigureApplication(options =>
    {
        options.AppName = "Orders";
        options.AppId = "orders";
    });

    monica.AddEventBus().UseNoOpDistributedEventBus();
    monica.AddBuildingBlocks();

    monica.AddJobScheduler()
        .UseSchedulerScope("orders")
        .UseInMemoryStore();

    monica.AddJobSchedulerUI();
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

With a durable production store, execution leases provide at-least-once recovery after a worker crash, while fencing rejects mutations from an expired lease. Each host schedules and executes the jobs it discovers under its own owner identity, and replicas coordinate through durable compare-and-swap operations. Concurrency gates use scheduler scope, owner, and logical `JobKey`. Jobs must still make external side effects idempotent or transactional; fencing does not turn arbitrary business effects into exactly-once operations.

`AddMonica(...)` records and validates the complete module graph for this host before applying registrations. The composition is isolated from other hosts in the same process.

Each `monica.Add*()` call returns a host-bound `ModuleRegistration<,>` that provider and capability extensions enrich inside the same callback. Module strategies declare dependencies with `Describe(ModuleDescriptor)` and declare structural business-type queries with `DeclareTypeDiscovery(...)`; Monica evaluates all non-empty plans through one type-universe scan and commits their matches deterministically.

Hosts that call `monica.AddModuleSystem()` receive an immutable, revisioned diagnostics snapshot, lazy assembly inventory, bounded option catalog with sensitive-value redaction, and sanitized portable exports. When `Monica.Core.UI` is installed, `monica.AddModuleSystemUI()` includes that Core diagnostics module automatically.

## Application operations

This release changes generated clients, operation IDs and the internal protocol. Rebuild and deploy contracts, roles and hosts together. Expose typed calls through a domain’s command or query API. Each handler implements one action. Group simple HTTP maintenance methods in a `ResourceService`. Declare public routes on implementation methods with `[PublicHttp]`. Typed methods receive a separate authenticated RPC binding unless marked `[LocalOnly]`. Configure `AddApplicationInvocation()` for callers and `AddApplicationEndpoints()` for receivers.

For resource queries, reference `Monica.ModelQuery` and use `AddRepository().AddResourceQueries()` for the EF Core executor. See the [reference application](https://github.com/Tairitsua/Monica/tree/dev/examples/Monica.ReferenceApplication) and [third-party notices](https://github.com/Tairitsua/Monica/blob/dev/THIRD-PARTY-NOTICES.md).

## Choose a UI surface

**Upgrading from the retired `Monica.UI` package?** Remove the old package reference and select the layers below. The `Monica.UI` namespace remains in use. Replace `AddUI(...)` with the registrations for your pages. Move workbench navigation configuration to `AddUIConsole(options => options.ConfigureNavigation(...))`. Rebuild all consumers against one Monica version and publish into a clean directory.

Replace `Monica.Application.UI` and `AddApplicationUI()` with `Monica.UI.Host`, `AddUIHost()` and the application registration your pages need. Register redirects with `AddUIHost().AddRouteRedirect(...)`. Import `Monica.UI.Routing` for the page catalog and inject `Monica.UI.Authorization.IPageAccess` for live page checks. Keep test-only theme setup in your UI suite.

For a Web executable that gets its pages from Razor class libraries, set `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>` in the executable project. Publish the host and its static assets together. The scheduler example contributes Console pages. Configure authentication and grant `JobScheduler.View` to the intended operators through the host’s authorization policy.

| Need | Select |
| --- | --- |
| Product pages with application-owned HTML and CSS | `Monica.UI.Host` and `AddUIHost(options => options.AddPageAssembly(typeof(ProductPage).Assembly))` |
| Local application operations from an Interactive Server page | `AddUIHost()` and `AddApplication()` for local execution, or `AddApplicationInvocation()` for generated clients |
| Optional local keyboard, popup and dialog behavior | `Monica.UI.Primitives` |
| Operational workbenches | The feature’s `.UI` package and module registration. These compose `Monica.UI.Console`. Add `AddUIShell()` for shared navigation. |
| Markdown with on-demand diagrams | `Monica.UI.Content` and the renderer’s styles in the owning document |

Product and Console can share a host. Moving between them loads a new document and circuit. Keep each page assembly on one surface and persist important drafts before leaving. The [reference application](https://github.com/Tairitsua/Monica/tree/dev/examples/Monica.ReferenceApplication) demonstrates Product alone and Product with optional diagnostics.

## Maturity tiers

- **Stable** packages include Core, BuildingBlocks, `Monica.DataChannel`, WebApi, Configuration, Repository, JobScheduler, OpenTelemetry, and UI runtime inspection.
- **Integrations** packages include optional EF Core, Redis, and SignalR adapters, plus `Monica.Kafka` and `Monica.EventBus.Kafka`.
- **Labs** packages include `Monica.DataChannel.Kafka`, `Monica.DataChannel.UI`, AI chat, skills and MCP, DevOps, profiling, and experimental capabilities.

The package catalog is validated in CI: Stable can depend only on Stable, Integrations can depend on Stable or Integrations, and Labs may opt into any tier.

## Learn more

- Documentation: https://monica.dpdns.org/
- Reference application: https://github.com/Tairitsua/Monica/tree/dev/examples/Monica.ReferenceApplication
- Repository: https://github.com/Tairitsua/Monica
- Issues: https://github.com/Tairitsua/Monica/issues

Monica is MIT licensed and remains pre-1.0 while its public architecture is finalized.
