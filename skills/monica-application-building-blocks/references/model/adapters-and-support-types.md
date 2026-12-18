# Adapters, lifecycle and support types

## Resource operations

Use a role-owned [resource service](../templates/operation.md) for resource reads and writes. Compose `IResourceQueryExecutor<TEntity>` with the repository when paging, streaming or selecting fields. Keep DTO projection near the resource and state transitions on the tracked entity. See [resource operations](../../../monica-infra-web/references/resource-operations.md).

Place shared conversions at `Domains.{Domain}/Mappers/Mapper{Subject}.cs`. Expose a named static method for each operation a caller uses.
For example, `ToDetail` maps a materialized entity and `ProjectRows` projects an `IQueryable` for database execution. Add `Create` or `ApplyUpdate` when a write path uses that conversion.
Use a Mapperly `partial` method for a complete structural copy or a provider-translatable projection. When an in-memory conversion selects a deliberate subset, write a C# initializer that names the fields it copies. Keep pure business conversions beside the generated methods.

Reference `Riok.Mapperly` in the project declaring the mapper. Share common settings through assembly defaults. With `RequiredMappingStrategy.Target`, promote `RMG012` to an error in `WarningsAsErrors` so an unmapped target member requires an explicit decision. See [Mapperly diagnostics](https://mapperly.riok.app/docs/configuration/analyzer-diagnostics/). Keep exceptions for null assignment, cloning and service-owned write fields explicit where they apply. The operation owns I/O, authorization and execution context.

## Startup seeder

Implement `ISeeder.SeedAsync` directly for finite, idempotent preparation with readiness dependencies. Inject `ILogger<TSeeder>` only if the seeder logs. Name the type and file for the outcome, for example `SeederDefaultOrders.cs`. Put it with the responsible domain or role. Autonomous core work needs its declared same-domain BackgroundRole. Use the existing execution scope and owning repositories for domain writes.

For registration, dependency ordering, Manual admission and readiness use `$monica-infra-jobs` → `references/startup-seeding.md`. A repeating task belongs to a [recurring job](../templates/job.md); never launch a permanent connection or timer from a seeder.

## Hosted service

Choose a [hosted service](../templates/hosted-service.md) when work owns start/stop or a continuous loop. A finite work item and its queue are not new kinds. Use a job instead if each run needs independent scheduling, history or operator control.

## Facade and other support types

A support type is not discovered just because it is named, annotated or injected. Classification still follows its actual contracts.

| Support type | Keep here | Move elsewhere |
| --- | --- | --- |
| Existing `*Facade` | A deliberate adapter with a real boundary | Display aggregation belongs in presentation; application orchestration belongs in an operation. Do not add a forwarding Facade for a page. |
| `Mapper{Subject}` | Pure conversions in the domain's `Mappers/` (see [resource mapping](#resource-operations)) | Keep I/O and authorization in the caller. |
| `Utils{Purpose}` | Pure helpers in the owning core or role's `Utilities/` | Give business rules to the entity or [domain service](../templates/domain-service.md). |
| DTO, value object or validator | The data shape, invariant value or input check | Do not use a transport DTO as persistence state. |
| `Module*` | Product bootstrap or a specific integration | Do not create a module for every feature. |

Use `$monica-application-ui` → `references/application-invocation.md` for business UI calls. Keep locally reusable domain rules on an entity or domain service. Reserve operation methods for independent execution boundaries. For genuinely new shared contracts, check [product specialization boundaries](naming-and-placement.md#product-specialization-boundaries).
