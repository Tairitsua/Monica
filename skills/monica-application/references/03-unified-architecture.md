# Unified application architecture

Use one development model for combined and split deployments. Business ownership belongs to domains, application responsibilities belong to domain-owned roles, and project references determine which implementations a host artifact contains. Deployment configuration places roles under logical AppIds. A normal host may compose most roles while a separate host carries OCR, GPU, native, licensed, or otherwise incompatible runtime dependencies. Create another host for a real dependency or runtime composition need, not for every role or AppId.

## Six separate architectural dimensions

Do not infer a network hop, database split or separate transaction from logical ownership or AppId placement alone. Evaluate each dimension by its actual contract:

| Dimension | Decides | Must not be inferred to imply |
| --- | --- | --- |
| **Domain** | Business rules, invariants, data and migration ownership | A separate database, process or transaction |
| **Role** | Application entry points, autonomous work and live resource ownership | Remote HTTP invocation for its ordinary handlers |
| **Host artifact** | Which implementations are compiled into this executable | That all included roles are active locally |
| **AppId** | Logical deployment placement of active roles across replicas | That another AppId's included ordinary operations require HTTP |
| **Invocation** | Whether a call runs Local (in-process) or via HTTP (authority, `[RunOnRole]`, inclusion) | That internal exposure means Local, or that cross-domain means HTTP |
| **UnitOfWork** | Which writes commit or roll back atomically | That same host or same connection string automatically shares a transaction |

Two corollary rules govern composition across domains:

- **Logical responsibility is distinct from transaction ownership.** Reusable command and query handlers express business outcomes and participate in the enclosing operation's UnitOfWork by default. Transaction boundaries, explicit aborts and outer conflict retries belong to the outermost operation owner; a child handler must not implicitly hijack ownership by opening its own independent DI scope for writes.
- **Simplest valid composition first.** When two domains' implementations are included locally and their contexts share a scoped connection under a compatible transaction owner, compose them directly through generated domain APIs with default `ApiTransaction.Shared` before introducing independent commits, asynchronous handoffs or compensation workflows. See `$monica-application-building-blocks` → `references/scenarios/composition-by-semantics.md`.

## Physical ownership

```text
src/
  Shared/
    Platform.Protocol/
      Application/                         # Stable role IDs and existing domain identifiers
      PublishedLanguages/DomainOrdering/{Requests,Models,Events}/
    Platform.Infrastructure/               # Product technical code reused by multiple domain/role owners
    Platform.Foundation/                   # Optional product-independent, Monica-independent library
    Platform.Testing/                      # Optional shared test support; no test cases
  Domains/
    Ordering/
      Domains.Ordering/
        {Entities,ValueObjects,DomainServices,Interfaces,Repository,Configurations}/
        Mappers/MapperOrder.cs
      Roles.Ordering/
        {HandlersCommand,HandlersQuery,HandlersEvent,Registration}/
        CrudServices/CrudServiceOrder.cs
        Controllers/                       # Explicit HTTP controllers when needed
      Roles.Ordering.Reporting/
        {HandlersQuery,BackgroundWorkers,Registration}/
    File/
      Domains.File/
      Roles.File/
      Roles.File.Ocr/                       # Native implementation remains owned by File
  AppHost/
    Product.Host/                          # Default business runtime composition
      Composition/                         # Whole-host modules, providers, UI, middleware and endpoints
    Product.Ocr.Host/                      # Only when separate native dependencies are needed
    Product.ApplicationCatalog/            # Optional generated ownership catalog for selective hosts
  Presentation/
    Product.UI/                            # Optional product presentation
  Migrations/
    Migrations.DomainOrdering/             # Only when the domain has actual migrations
    DesignTime.Common/                     # Only when shared tooling is needed
    MigrationRunner/                       # Explicit migration execution
  Orchestration/
    Product.AppHost/                       # Optional local orchestration executable
```

Create only projects and folders with actual responsibilities. A role is already an application-layer boundary; do not add an `Application/` wrapper inside `Roles.*`. A specialized role needs distinct application responsibility, ingress, autonomous work, integration, or scaling. An entity, CRUD feature, page, or handler does not by itself require another role or Monica module. A second executable does not move its role out of the owning domain.

Keep named business conversions in the owning domain's `Mappers/Mapper{Subject}.cs`. Roles call the published methods.
A handler or transport adapter owns conversion of its private input or output types alongside that code.
Keep dependencies directed from roles to the domain core and from the domain core to published contracts.

| Project | Responsibility and references |
| --- | --- |
| `Platform.Protocol` | Published requests, DTOs, events, stable role IDs, existing domain identifiers, and generated API interfaces. May use independent Foundation values and Monica contract/annotation APIs. No implementations, persistence bases, options, provider/UI setup, deployment addresses or environment files. |
| `Platform.Infrastructure` | Product-specific technical code on Monica reused by multiple domains or roles: adapters, persistence bases and technical policies/contracts. May reference Protocol, Foundation and the Monica capabilities it uses; never domain cores, roles or hosts. |
| `Platform.Foundation` | Optional code that could ship independently of this product and Monica, such as coordinate mathematics. May use third-party libraries; references no Monica or other Platform project. |
| `Platform.Testing` | Optional shared fixtures, factories and doubles. May reference production projects and Monica.Testing. Contains no test cases and is never referenced by production. |
| `Domains.{Domain}` | Domain rules and owned persistence, including repositories and contexts. May use Infrastructure, Protocol and Foundation; never references role implementations or peer domain implementations. |
| `Roles.{Domain}[.{Purpose}]` | Application handlers and role-owned runtime integrations. References its own domain core and shared contracts; never references peer roles or peer domain implementations. |
| `Product.Host`, justified specialized hosts | Native composition of their actual local implementations, generated clients and local receivers. Whole-host module/provider choices, UI shell, middleware and product endpoints stay in the host's Composition folder. May reference an optional generated catalog and UI. |
| `Product.ApplicationCatalog` | Optional host build artifact containing generated domain, role and operation ownership without runtime implementation dependencies. References Protocol normally and implementations as build-only metadata inputs. It is not a Platform responsibility. |
| `Product.UI` | Layout, pages and presentation state. References Protocol and selected UI capabilities; never repositories, handlers, domain cores, or host composition. |
| `Migrations.Domain{Domain}` | The domain's real migrations, snapshots and design-time factories. References its core and migration helpers, never roles or the business host. |

Application code must invoke every business Command or Query through its owning domain's generated `I{Domain}CommandApi` or `I{Domain}QueryApi`. This includes same-domain calls, cross-domain technical coordination and operations sharing a transaction. Publish an independent business operation when its method is missing. Internal steps use their owner's method, entity, repository or domain service. Monica owns mediator dispatch and handler activation.

The four Platform names describe allowed responsibilities, not four mandatory projects. Keep code with its only consumer until it has actual shared owners. Monica-based code useful to unrelated products belongs in Monica rather than in Foundation. Infrastructure does not select the entire host's modules or become a dependency barrel that makes Protocol transitively import runtime providers and UI. Reusable technical code does not justify moving one domain's repository into Platform.

Production dependency direction is Host → Roles → own Domain → Infrastructure → Protocol → Foundation; references may skip levels downward. No production library references a host or testing library, and domain cores never reference one another. Enforce those boundaries with focused project-reference checks, including a Protocol dependency allow-list and absence of copied environment files. Shared test support and executable tests follow [the production behavior owner](../../monica-application-unit-testing/references/project-naming.md).

## Scaling a large solution

**Allowed — large roles.** Keep the Building Block kind first. When a role has many handlers, group either handler folder by one business topic level, for example `Roles.Ordering/HandlersCommand/Fulfillment/CommandHandlerReleaseOrder.cs`. Keep the default flat elsewhere. Do not create a directory per use case or require a matching request folder. Published request namespaces may independently add a topic below `PublishedLanguages.Domain{Domain}.Requests`; prefer at most one level in application code even though the generator accepts deeper descendants. Topics do not create new domain APIs.

**Allowed — very large multi-domain products.** Small and medium products keep one `Platform.Protocol`. When a single contract project becomes impractical, a domain may publish through `{Domain}.Contracts` at the Protocol layer. Each domain has exactly one authoritative assembly for its published contracts and generated interfaces. Consumers and catalog projects reference that assembly directly; `Platform.Protocol` need not forward them.

- Keep the `*.PublishedLanguages.Domain{Domain}.Requests` namespace rule and generator on the owning assembly. A project name or topic does not change the domain identity.
- Never reference Domain implementations, Roles, Repository or Host projects from a contract assembly. Keep contract dependencies acyclic and shared identifiers in a single lower-level owner. Do not redeclare `[assembly: ApplicationDomain(...)]`; the domain core alone owns it.

## Ownership, artifact composition and compiled metadata

A domain is a business and data owner. A role is one domain-owned application responsibility. An artifact is a compiled dependency composition. An AppId is a logical deployment application shared by replicas, while an InstanceId identifies a process. These concepts are independent: one artifact can run under several AppIds, and a product can deploy different artifacts. Existing node identity, authority and primary/secondary policy remain independent of role selection.

Reuse the product's existing domain identifiers; do not add a second independently maintained domain registry. Declare stable role constants in Protocol. Dotted role names are exact identifiers: `ordering` does not enable `ordering.reporting`. Project, artifact or class renames do not rename these identifiers.

Configure domain display names and descriptions once through Core's [shared domain catalog](../../monica-infra-hosting/references/domain-catalog.md). ApplicationModel contributes compiled identities; infrastructure, UI, and diagnostic consumers share `IDomainCatalog`. Keep domain metadata separate from assembly ownership, deployment placement, and observed instances. Generated [API usage evidence](../../monica-infra-hosting/references/application-model.md#compiled-api-dependency-evidence) describes source-to-target dependencies independently of host placement; a host's loaded assemblies or available API clients do not imply dependencies on every domain.

Declare ownership once in each implementation assembly:

```csharp
// Domains.Ordering/Registration/DomainMetadata.cs
[assembly: Monica.ApplicationModel.Annotations.ApplicationDomain(ProductDomains.Ordering)]

// Roles.Ordering.Reporting/Registration/RoleMetadata.cs
[assembly: Monica.ApplicationModel.Annotations.ApplicationRole(ProductRoles.OrderingReporting, ProductDomains.Ordering)]

// Each business host's ApiGenerationConfig.cs
[assembly: Monica.ApplicationModel.Annotations.ApplicationHost]
```

These are separate source files in separate projects. `ProductDomains` and `ProductRoles` denote product-owned identifiers. One role implementation assembly has one owner; independently activated responsibilities use separate role projects. The owning contract assembly generates interfaces first, and role libraries and UI compile against those interfaces. Do not maintain repeated handler-marker lists or handwritten clients per role.

Publish internal calls with `[ApplicationOperation]` and public REST operations with `[HttpEndpoint]`, never both. Both belong in Protocol's published request namespace and have Local and remote delivery. A role-local `[HttpEndpoint]` outside that namespace is public HTTP only. Do not call the reserved application transport from a browser.

A host containing every implementation needs no separate catalog. For different implementation sets, put a generated `{Product}.ApplicationCatalog` under `src/AppHost/`. It describes omitted owners without shipping their dependencies. Each selective host references the catalog and only its local implementations. Never hand-edit snapshots, load missing implementations dynamically or copy omitted native assets. Use [catalog build inputs](../../monica-infra-hosting/references/application-model.md#declare-ownership-and-shared-catalog) and [host composition](../../monica-infra-hosting/references/host-composition.md) for setup.

## Deployment and active resources

The deployment map assigns each known product role to exactly one logical application in the selected scope. Replicas share their AppId and role set. This example places Ordering and Reporting under separate AppIds. To run them together, assign both IDs to `product-api.Roles`, remove the `product-reporting` entry, and run an artifact that includes both implementations.

```json
{
  "Application": {
    "AppId": "product-api",
    "AutonomousWork": true
  },
  "Deployment": {
    "Scope": "product-uat",
    "Applications": {
      "product-api": {
        "AppName": "Ordering API",
        "Roles": [
          "ordering"
        ]
      },
      "product-reporting": {
        "AppName": "Ordering reports",
        "Roles": [
          "ordering.reporting"
        ]
      }
    }
  }
}
```

Each compiled role needs one explicit owner. A combined deployment assigns several included roles to one AppId; split deployments can reuse one artifact or build specialized artifacts. A selective host can place catalog-only roles remotely but cannot activate them locally. Use one complete topology and a scalar current AppId. For host registration, input precedence and validation see [application model composition](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations).

Project references own artifact composition; deployment values own AppId/role placement and the image used for each workload. Preserve this distinction instead of adding arbitrary profile manifests or another artifact identity registry. A fully combined process must use an artifact that actually contains all selected implementations and their dependencies. Do not create an additional combined executable unless that deployment is needed. Role placement is frozen until restart. Runtime discovery adds live instances and addresses; it does not redefine ownership or install code.

Included ordinary handlers, passive services, repositories and in-operation local event behavior remain available locally even when their owning role is inactive. Local calls need their actual passive dependencies and database credentials. A selective host need not carry stores or native dependencies solely for an omitted remote implementation. Role selection is not a database access-security boundary.

Role-owned autonomous jobs, external subscriptions, hosted services and shared resources use the same validated placement. `Application:AutonomousWork` defaults to true; false keeps eligible explicit execution available while holding unsolicited participation. Monica derives Disabled, Manual or Automatic for each resource. A domain core declares a same-domain BackgroundRole only when it owns autonomous resources; passive behavior requires no such assignment. Work belonging to several roles keeps its actual role entry points rather than relabeling them with one core default. A local invariant event handler remains distinct from an external subscriber.

Framework modules retain registration provenance across deferred callbacks and factories, and decide activation per resource. A shared framework worker does not own every store it executes. Outbox delivery is anchored to its DbContext's owner; another role's callback cannot claim that context. Narrow process-memory initialization can use `[ProcessLocal]` under the [startup and local execution contract](04-startup-and-local-execution.md). That contract also owns the Manual capability boundaries, readiness and explicit shared-write implications. Applications maintain no second role list or generic manual execution engine.

Durable workload ownership defaults to the stable role ID, independently of AppId. Set `ApplicationRole.WorkloadOwner` when the scheduler namespace has its own stable identifier. Role moves require controlled deployment takeover, compatible code/schema versions and preservation of durable job/subscriber identities. Provider leases and retries do not supply exactly-once business side effects.

## Native domain and role registration

Place `ApplicationRegistration` alongside its owner's assembly declaration in `Registration/`. Keep passive services needed by ordinary callers separate from active subscriptions, jobs and integrations. An autonomous domain core needs a same-domain `BackgroundRole`. Host-selected integrations belong in `Composition/`, not in the role library.

For an isolatable role, scope Startup options to its real consumers and check whether siblings can operate while that role is unavailable. Follow [registration and activation](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations) and [startup fault policy](../../monica-infra-hosting/references/application-model.md#startup-fault-policy) for the supported hooks and failure modes.

## Calls and required execution location

Use stable domain APIs across combined and split hosts. Several roles may contribute operations to one domain interface. Splitting a role or artifact does not create another published domain. A client routes each operation using its own compiled owner, never a guessed domain-wide destination. See [invocation](../../monica-infra-execution/references/invocation.md) for generation, routing and registration.

Required execution placement remains exceptional:

```csharp
[HttpEndpoint(ApiHttpMethod.Post, "messages/send")]
[Monica.ApplicationModel.Annotations.RunOnRole(ProductRoles.MessageConnection)]
public sealed record CommandSendMessage(Guid MessageId) : ICommand;
```

Use this only when execution needs the role's live resources or ownership, not to force remote calls merely because another artifact omits a handler. Persisting a message can remain ordinary local work while sending over an owned socket requires that role. The request's required role must agree with its handler's owner. Review [authority routing](../../monica-infra-execution/references/caller-context-and-authority.md) when a different deployment scope owns an operation. Keep private multipart, file export and integration endpoints in their owning role; they do not become published APIs automatically. Check [receiver admission](../../monica-infra-web/references/endpoints-and-execution.md#role-owned-endpoint-admission) separately from Local availability.

## Persistence and migration ownership

Operations select persistence through their owning domain, never through current AppId, artifact name or selected role list. Domain roles share that domain's stores. A domain may own current/history contexts or several stores; a new role or executable does not create another database.

Keep domain-owned migration projects at top-level `src/Migrations/Migrations.Domain{Domain}` regardless of role or physical database placement. Follow [database layout and migrations](05-database-migrations.md) for context chains, design-time composition, history and shared-table ownership, runner preflight, and database consolidation. Business replicas consume explicitly prepared schemas; they do not automatically apply migrations.

Prefer one relational database unless data isolation, capacity or independent operations justify separation. Keep domain-owned contexts, tables/schemas and migration chains; use published APIs across domains rather than peer repositories or direct table access. Domain and role boundaries do not require separate databases.

Moving a role must not silently weaken atomicity. Verify [transaction participation](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) before changing placement; matching connection strings do not establish a shared transaction.

The reference application in the Monica checkout (`examples/Monica.ReferenceApplication/README.md`) demonstrates host-owned composition, both Ordering roles, the local Manual profile and native job execution with the existing business UI. Its in-memory repository does not demonstrate distributed persistence or transactional rollback. Use [startup and local execution](04-startup-and-local-execution.md) when adapting its deployment inputs or local profile.
