# Adapters, lifecycle and support types

`CrudApplicationService`, `Seeder`, `HttpApi` and `HostedService` are four [discoverable kinds](building-blocks.md), not helper conventions. Choose the smallest adapter or lifecycle the requirement actually needs. Discovery neither registers the capability nor authorizes bypassing domain invariants.

## Bounded CRUD

`CrudService<TEntity, TKey, TDetail, TRow, TQuery>` implements `ICrudApplicationService` and is classified as `CrudApplicationService`. Use it for bounded persistence-facing CRUD. The feature owns the detail conversion, row projection, entity construction, and tracked updates. Declare the write actions that the resource supports. Use request handlers and entity methods to enforce the invariants of commands with meaningful state transitions.

Pass the concrete repository's `IEfEntityStore` view and the scoped `ICachedServiceProvider` to the CRUD base constructor. Inject `ILogger<TConcreteService>` separately if the resource logs. The [repository rules](../templates/repository.md) bound this exception: ordinary handlers, jobs, and domain services still inject `IRepository{Aggregate}`. Do not widen the business interface or add a forwarding repository layer.

Name the concrete service `CrudService{Resource}` and place its same-named file in the owning role's `CrudServices/` directory.

Place shared conversions at `Domains.{Domain}/Mappers/Mapper{Subject}.cs`. Expose a named static method for each operation a caller uses.
For example, `ToDetail` maps a materialized entity and `ProjectRows` projects an `IQueryable` for database execution. Add `Create` or `ApplyUpdate` when a write path uses that conversion.
Use a Mapperly `partial` method for a complete structural copy or a provider-translatable projection. When an in-memory conversion selects a deliberate subset, write a C# initializer that names the fields it copies. Keep pure business conversions beside the generated methods.

Reference `Riok.Mapperly` in the project declaring the mapper. Share common settings through assembly defaults. With `RequiredMappingStrategy.Target`, promote `RMG012` to an error in `WarningsAsErrors` so an unmapped target member requires an explicit decision. See [Mapperly diagnostics](https://mapperly.riok.app/docs/configuration/analyzer-diagnostics/). Keep exceptions for null assignment, cloning and service-owned write fields explicit where they apply. I/O, authorization and transactions belong in the service.
See [typed CRUD services](../../../monica-infra-web/references/typed-crud.md) for the action and projection contracts and [transactions](../../../monica-infra-persistence/references/transactions.md) for execution.

## Startup seeder

Implement `ISeeder.SeedAsync` directly for finite, idempotent preparation with readiness dependencies. Inject `ILogger<TSeeder>` only if the seeder logs. Name the type and file for the outcome, for example `SeederDefaultOrders.cs`. Put it with the responsible domain or role. Autonomous core work needs its declared same-domain BackgroundRole. Use the existing execution scope and owning repositories for domain writes.

For registration, dependency ordering, Manual admission and readiness use `$monica-infra-jobs` → `references/startup-seeding.md`. A repeating task belongs to a [recurring job](../templates/job.md); never launch a permanent connection or timer from a seeder.

## Hosted service

Choose a [hosted service](../templates/hosted-service.md) when work owns start/stop or a continuous loop. A finite work item and its queue are not new kinds. Use a job instead if each run needs independent scheduling, history or operator control.

## Controller

Prefer a [request-owned endpoint](../templates/request.md). When transport behavior itself requires a handwritten `ControllerBase`, place the thin `HttpApi` adapter in the role's `Controllers/` folder. Use the generated domain API for a business call. Keep domain decisions outside the controller, leave generated mediated controllers to the generator, and never repeat MVC bindings on a [request handler](../templates/request-handler.md). See `$monica-infra-web` → `references/endpoints-and-execution.md`.

## Facade and other support types

A support type is not discovered just because it is named, annotated or injected. Classification still follows its actual contracts.

| Support type | Keep here | Move elsewhere |
| --- | --- | --- |
| Existing `*Facade` | A deliberate adapter with a real boundary | Display aggregation belongs in presentation; application orchestration belongs in a handler. Do not add a forwarding Facade for a page. |
| `Mapper{Subject}` | Pure conversions in the domain's `Mappers/` (see [CRUD mapping](#bounded-crud)) | Keep I/O and authorization in the caller. |
| `Utils{Purpose}` | Pure helpers in the owning core or role's `Utilities/` | Give business rules to the entity or [domain service](../templates/domain-service.md). |
| DTO, value object or validator | The data shape, invariant value or input check | Do not use a transport DTO as persistence state. |
| `Module*` | Product bootstrap or a specific integration | Do not create a module for every feature. |

Use `$monica-application-ui` → `references/application-invocation.md` for business UI calls. A DI-registered `Operation`, `Processor` or `Coordinator` must not replace a handler, entity or domain service merely because it is private to one feature. For genuinely new shared contracts, check [product specialization boundaries](naming-and-placement.md#product-specialization-boundaries).
