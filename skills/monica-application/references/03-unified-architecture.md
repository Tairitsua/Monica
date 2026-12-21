# Unified application architecture

Use one development model for combined and split deployments. The [everyday boundaries](../SKILL.md) separate ownership, activation, delivery and commit. Start with one artifact. Add a role for a distinct responsibility, integration or scaling need. Add another executable for concrete dependency or runtime constraints such as a licensed native library or GPU runtime.

## Start with one HTTP role

With .NET 10 and the matching `Monica.Templates` package installed, run `dotnet new monica-orders --name Acme.Orders`. For a different build on a local feed, add `--framework-version <exact-version>` before the first restore. Follow `Acme.Orders/README.md` to start the API project on loopback. Use the `data.id` returned by `POST /orders` to verify `GET /orders/{id}` in the same process.

| Project | First responsibility |
| --- | --- |
| Domain | Declare `[assembly: ApplicationDomain("Ordering")]` and own the order store. |
| Role | Declare `[assembly: ApplicationRole("ordering", "Ordering")]`. Keep [HTTP-only actions](../../monica-application-building-blocks/references/templates/operation.md#http-only-actions) and DTOs together. |
| Host | Declare `[assembly: ApplicationHost]`, configure AppId and role placement, register the singleton store with DI and call `AddApplicationEndpoints()`, `UseMonica()` and `MapMonica()`. |

Reference `Monica.Generators` privately in all three projects. Add a protocol project for typed callers or shared messages. Add `ApplicationRegistration` when a domain or role needs to control registration or activation. An in-memory demo loses data on restart.

## Physical ownership

```text
src/
  Shared/
    Platform.Protocol/
      Application/                      # Shared domain and role IDs
      Domains/Ordering/
        IOrderingCommandApi.cs
        IOrderingQueryApi.cs
        {Models,Events}/
    Platform.Infrastructure/
    Platform.Foundation/
    Platform.Testing/
  Domains/Ordering/
    Domains.Ordering/
      {Entities,ValueObjects,DomainServices,DomainEvents,Repositories,Persistence,Configurations}/
      Mappers/MapperOrder.cs
    Roles.Ordering/
      Commands/CommandHandlerApproveOrder.cs
      Queries/QueryHandlerGetOrders.cs
      Resources/ResourceOrderStatus.cs
      {EventHandlers,Jobs,HostedServices,Seeders,Configurations,Registration}/
    Roles.Ordering.Reporting/
      Queries/QueryHandlerGetOrderSummary.cs
      {Jobs,Registration}/
  AppHost/
    Product.Host/Composition/
    Product.ApplicationCatalog/
  Presentation/Product.UI/
  Migrations/
    Migrations.DomainOrdering/
    DesignTime.Common/
    MigrationRunner/
  Orchestration/Product.AppHost/
```

Create only the projects the product uses. Keep production dependencies directed downwards and enforce them with focused project-reference checks.

| Project | Ownership and legal references |
| --- | --- |
| `Platform.Foundation` | Optional product-independent library. May use third-party libraries. No Monica or other Platform dependencies. |
| `Platform.Protocol` | Domain APIs, DTOs, events and stable identifiers. May use Foundation and Monica contracts. Exclude implementations, persistence, UI, deployment settings and transitive provider dependencies. |
| `Platform.Infrastructure` | Product-specific technical adapters, persistence bases or shared policies used by multiple owners. May reference Protocol, Foundation and Monica. |
| `Domains.{Domain}` | Own rules, state and persistence. May use shared projects. Never reference roles or peer domains. |
| `Roles.{Domain}[.{Purpose}]` | Operations and integrations. References its own domain and shared projects. No peer implementations. |
| `Product.Host` | Executable composition of available implementations, optional catalog, UI, modules, providers, middleware and receivers. No production library depends on a host. |
| `Product.UI` | Layout, pages and presentation state using Protocol and UI capabilities. Keep domain implementations and repositories out. |
| `Platform.Testing` | Optional shared test support with access to production projects. Keep runnable tests with the [production behavior owner](../../monica-application-unit-testing/references/project-naming.md). Production code never references tests. |

Keep a private conversion beside its operation. Shared business conversions belong in the domain's `Mappers/Mapper{Subject}.cs`. Keep product-specific code with its sole consumer until another owner needs it.

## Scaling a large solution

Keep kind folders flat. Trace workflows spanning roles through requirements, generated dependencies and tests. Give each action one physical owner.

Products that share contracts normally use one `Platform.Protocol`. Very large products may move a domain's contracts into `{Domain}.Contracts` at the same layer. Keep one authoritative contract assembly per domain. Consumers and catalog projects reference it directly. Keep contract dependencies acyclic, shared IDs in one lower-level owner and the assembly-level domain declaration in the domain core.

## Ownership, artifact composition and compiled metadata

Declare stable role constants in Protocol and reuse existing domain identifiers. Dotted role names match exactly. Renaming an artifact or moving a role preserves these identifiers. Use Core's [domain catalog](../../monica-infra-hosting/references/domain-catalog.md) for display names and descriptions.

Each implementation assembly declares its owner. These declarations belong in three separate projects.

```csharp
// Domains.Ordering/Registration/DomainMetadata.cs
[assembly: Monica.ApplicationModel.Annotations.ApplicationDomain(ProductDomains.Ordering)]

// Roles.Ordering.Reporting/Registration/RoleMetadata.cs
[assembly: Monica.ApplicationModel.Annotations.ApplicationRole(ProductRoles.OrderingReporting, ProductDomains.Ordering)]

// Product.Host/ApiGenerationConfig.cs
[assembly: Monica.ApplicationModel.Annotations.ApplicationHost]
```

One role assembly has one owner. Different roles may implement different methods of a [domain API](../../monica-application-building-blocks/references/templates/application-contract.md). A complete host or product catalog checks unique implementations and route identity. Use [compiled API dependencies](../../monica-infra-hosting/references/application-model.md#compiled-api-dependency-evidence) to trace static calls independently of runtime traffic.

A complete host needs no separate catalog. For differing implementation sets generate `{Product}.ApplicationCatalog` under `src/AppHost/`. Reference Protocol normally and implementations as build inputs only. Each selective host references the catalog and its actual implementations. This describes omitted owners without shipping their native dependencies. See [catalog inputs](../../monica-infra-hosting/references/application-model.md#declare-ownership-and-shared-catalog).

## Deployment and active resources

Assign every role to exactly one logical AppId per scope. Replicas share an AppId and have distinct InstanceIds. An artifact can serve several AppIds, each activating a subset of the roles it includes. A catalog-only role requires a remote owner. Use one complete [deployment map](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations) and select the current AppId separately.

| Change | Consequence |
| --- | --- |
| Assign Ordering and Reporting to one AppId | The artifact must include both implementations. |
| Move Reporting to another AppId using the same image | Reporting's HTTP receivers and autonomous ownership move. An ordinary call can still use the packaged implementation locally. |
| Remove Reporting from the Ordering artifact | Keep its owner in the catalog. Remote-capable calls need an HTTP provider and admitted receiver. Local-only calls require the implementation. |
| Add replicas | Preserve role IDs and durable job and subscriber identities. Verify lease, retry and idempotency requirements. |

Placement is frozen until restart. Discovery supplies live addresses. Durable work defaults to the role ID. Set `ApplicationRoleAttribute.WorkloadOwner` only to preserve an existing scheduler namespace across a rename. Coordinate takeover and verify schema and code compatibility when moving a role.

## Native domain and role registration

Keep `ApplicationRegistration` in the owner's `Registration/` directory. Register dependencies for ordinary calls passively and subscriptions, jobs and owned integrations actively. An autonomous domain core needs a same-domain `BackgroundRole`. Host-selected integrations stay in `Composition/`.

Use [registration and activation](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations) for callbacks and [startup fault policy](../../monica-infra-hosting/references/application-model.md#startup-fault-policy) for role isolation. Check whether siblings can operate without the isolated role. Passive operations still need their own credentials. Placement grants no database access or user permissions.

## Calls and required execution location

A call to persist a message may run locally on a passive replica. To send through a socket held by the active role, use `[Operation(Placement = OperationPlacement.ActiveOwner)]` on that API method. The call can still run locally when its owner is active. Check [authority routing](../../monica-infra-execution/references/caller-context-and-authority.md) and [receiver admission](../../monica-infra-web/references/endpoints-and-execution.md#role-owned-endpoint-admission) separately.

## Persistence and migration ownership

Each domain owns its contexts and migrations across roles and AppIds. Prefer one relational database where local writes must be atomic. Before changing deployment verify [transaction participation](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) and [composition by business outcome](../../monica-application-building-blocks/references/scenarios/composition-by-semantics.md).

Keep `Migrations.Domain{Domain}` with its domain core and design-time dependencies. A separate runner prepares schemas before business replicas start. Follow [database migrations](05-database-migrations.md) for history, shared tables and preflight.

`examples/Monica.ReferenceApplication/README.md` demonstrates both Ordering roles, business UI and [local Manual execution](04-startup-and-local-execution.md). Its in-memory repository demonstrates behavior without providing evidence of transactional rollback.
