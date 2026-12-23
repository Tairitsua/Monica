# Unified application model

`Monica.ApplicationModel` composes compiled domain/role ownership, artifact-included local implementations, and startup placement without requiring HTTP, persistence, or API packages. Use `$monica-application` for solution layout; this reference owns registration and runtime behavior.

## Declare ownership and shared catalog

Protocol can be one shared project or separate `{Domain}.Contracts` assemblies. Reference `Monica.ApplicationModel` for contract and operation annotations, `ApiTransaction` and permission metadata. Use `Monica.Application` in execution projects. Include every contract assembly in catalog and host compilation.

Configure product domain display labels once via [domain catalog](domain-catalog.md), then annotate domain cores, role libraries, and hosts (`Monica.ApplicationModel.Annotations`):

```csharp
// Domains.Ordering
[assembly: ApplicationDomain(ProductDomain.Ordering)]

// Roles.Ordering
[assembly: ApplicationRole("ordering", ProductDomain.Ordering)]

// Roles.Ordering.Reporting
[assembly: ApplicationRole("ordering.reporting", ProductDomain.Ordering)]

// Executable host
[assembly: ApplicationHost]
```

- Identifiers are ordinal and must remain distinct under case-insensitive configuration lookup (`ordering` does not select `ordering.reporting`).
- `WorkloadOwner` on `ApplicationRole` defaults to the role ID (independent of `AppId`); set it only to preserve a pre-existing durable job owner namespace across renames. Distinct roles cannot share a `WorkloadOwner`.
- **Shared catalog for selective hosts:** create a catalog project with `<MonicaApplicationCatalog>true</MonicaApplicationCatalog>`, reference the owning contract assemblies normally, add the `Monica.Generators` analyzer to annotated cores/roles, and reference implementation projects from the catalog as metadata-only inputs (`ReferenceOutputAssembly="false"`, `Private="false"`, `PrivateAssets="all"`; for source consumption import `src/Tooling/Monica.Generators/build/Monica.ApplicationCatalog.targets`; NuGet imports `build/Monica.Generators.targets`). Build the solution once after clean checkout so IDE design-time builds see exported metadata.

## Compiled API dependency evidence

The v4 application catalog records the owning role of each method for selective hosts. Rebuild producers, catalog and hosts together. An omitted role can still be reached through remote-capable methods on its domain APIs. An internal receiver requires [transport admission](../../monica-infra-execution/references/caller-context-and-authority.md#authenticate-the-receiving-transport).

Inspect `IApplicationModel.Operations` by operation ID. `Binding` identifies an implementation packaged in this host. Inspect `PublicHttpBinding` and `InternalRpcBinding` independently, or enumerate `HttpBindings`. A remote-only declaration may have an RPC plan without a local implementation. Local-only methods have no HTTP plan. Parameter sources follow declaration order and exclude cancellation. These plans describe available transports. To identify which one received a call, inspect the [execution feature](../../monica-infra-execution/references/execution-pipeline.md) for that invocation. Rebuild contract and role assemblies together when changing a method signature or route.

Statically resolved calls on `[ApplicationContract]` interfaces appear in `IApplicationManifest.Dependencies` and `IApplicationModel.Dependencies`. Unused injected clients, reflection, dynamic dispatch, events and external callers are excluded. These edges describe dependencies independently of delivery and traffic.

## Compose placement and registrations

For host-selected integrations such as optional workbenches, set `ModuleApplicationModelOption.ConfigureActiveRole`. The host receives the exact role ID and an `ApplicationRegistrationContext` once for each locally active role admitted by startup preflight. It can add modules and service descriptors after the roles finish registering, including in manual mode. Keep runtime resources in the owning role.

Supply the complete `Deployment:Applications` map in **one provider** or set `ModuleApplicationModelOption.Applications` in code. The highest-priority provider defining the map replaces it entirely. Setting only `Deployment:Applications:orders-api:Roles:1` loses index 0 and every other application. For a split, put the full map in `appsettings.Split.json` and select the process with `Application__AppId`.

```json
{
  "Application": { "AppId": "orders-api" },
  "Deployment": {
    "Applications": {
      "orders-api": { "AppName": "Order API", "Roles": ["ordering"] },
      "orders-reports": { "AppName": "Order reports", "Roles": ["ordering.reporting"] },
      "orders-tools": { "Roles": [] }
    }
  }
}
```

Use [`AddApplicationInvocation()`](../../monica-infra-execution/references/invocation.md) for typed callers and [`AddApplicationEndpoints()`](../../monica-infra-web/references/endpoints-and-execution.md) for receivers. Each brings in `AddApplication()` and `AddApplicationModel()` automatically. Select `AddApplicationModel(...)` explicitly for model options or a model-only host.

- Every known product role needs exactly one owner. Roles assigned to the current `AppId` need local implementations. A pure caller can declare `Roles: []`.
- The current `Application:AppId` selects an entry. Its `AppName` defaults to the AppId. `Deployment:Scope` supplies the default scheduler scope and telemetry deployment environment. Configuration changes require restart.
- **Assembly registrations:** attach `Registration = typeof(ReportingRegistration)` (`ApplicationRegistration`) on `ApplicationRole` or `ApplicationDomain(..., BackgroundRole = "...")` (a domain core with `ConfigureActive` or autonomous resources requires `BackgroundRole` naming a role in the same domain):

```csharp
[assembly: ApplicationRole("ordering.reporting", ProductDomain.Ordering,
    Registration = typeof(ReportingRegistration))]

public sealed class ReportingRegistration : ApplicationRegistration
{
    public override void ConfigurePassive(ApplicationRegistrationContext context)
        => context.Services.AddScoped<ReportReader>();

    public override void ConfigureActive(ApplicationRegistrationContext context)
        => context.Monica.AddJobScheduler().UseInMemoryStore();
}
```

The concrete `ApplicationRegistration` belongs to the declaring assembly and needs a public parameterless constructor. After `AddMonica` freezes identity, discovery and topology, all included owners run `ConfigurePassive`, then locally active owners run `ConfigureActive` (`context.IsActive` = local placement; `context.IsAutonomous` also requires `Application:AutonomousWork = true`). Callbacks register descriptors/modules only—never resolve services, open connections, start background work or depend on another callback's order. Read frozen Startup options with `context.GetStartupOptions<T>()` from `Monica.Configuration.Bootstrap`. Use `context.IsAutonomous` to guard imperative participation in shared resources, not to hide Manual definitions.

## Startup fault policy

Role criticality defaults to `RoleCriticality.Required`; declare isolatable roles with `Criticality = RoleCriticality.Optional` or override via `Application:RoleFaultPolicy:RoleCriticalityOverrides:<roleId>`. `Application:RoleFaultPolicy:Mode` defaults to `Auto`:

| Mode | Startup configuration, hosted-service startup, or channel composition fault |
| --- | --- |
| `Auto` | Required fault fails startup; Optional fault isolates the role if another assigned role survives; single assigned role or total loss fails startup. |
| `FailFast` | Any assigned role fault fails startup. |
| `IsolateAll` | Host starts for diagnostics with faulted roles isolated; Required isolation or total loss makes readiness `Unhealthy`. |

| Runtime quarantine | Host readiness and shutdown |
| --- | --- |
| `Auto` / `IsolateAll`, optional role with healthy sibling | `Degraded` (HTTP 200); siblings keep serving. |
| Any mode, required role or all assigned roles lost | `Unhealthy` (HTTP 503); multi-role hosts stay up for diagnostics. |
| `FailFast` (single-role) or `Auto` with `StopHostOnSingleRoleRuntimeFault = true` | `Unhealthy` (HTTP 503) and requests graceful shutdown after participants drain. |

- A quarantined role refuses HTTP and typed operations with `ServiceUnavailable` (503). Local admission can throw `RoleUnavailableException`, a `BusinessException` carrying the same status. Catch the specific type when distinguishing availability from a business rule.
- Once quarantined, a role stays unavailable until restart. Passive registrations still run on every placement; faulted roles skip `ConfigureActive`. Report critical runtime faults via `IRoleFaultCoordinator.ReportRuntimeResourceFault(...)` and check `IRoleHealthStateProvider.IsRoleFaulted` at admission.
- See [Startup validation](../../monica-infra-configuration/references/options-and-validation.md) for role-scoped `RequiredByRoles` preflight.

## Activation boundaries

| Entry | Behavior when implementation is included in this artifact |
| --- | --- |
| Ordinary contract operations, repositories, passive services, local events | Available when packaged, subject to authority and health. |
| Distributed EventBus subscriptions | Active role only; Manual mode holds external participation. |
| JobScheduler definitions & `IHostedService` | Active role only (grouped by `WorkloadOwner`); Manual isolates jobs in memory and holds hosted services. |
| Startup seeders | Manual holds until explicit run. `[ProcessLocal]` cannot start held prerequisites. Only `[RoleCriticalResource]` requests quarantine on terminal execution failure. |
| DataChannel setups | Manual holds until explicit start. `DataChannelPartiallyRunning` identifies initialized peers alongside channels that need repair. An endpoint failure leaves the role active. |
| HTTP receivers and `ActiveOwner` methods | Require active ownership. A typed call can reach a remote owner when its exposure permits. |

A role is an execution/composition boundary, not an authorization or database isolation boundary. See [API invocation](../../monica-infra-execution/references/invocation.md), [transactions](../../monica-infra-persistence/references/transactions.md), and service discovery (`$monica-infra-coordination` → `references/service-discovery.md`).
