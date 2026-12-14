# Naming and placement

First identify the [discovered kind](building-blocks.md) and the domain or role that owns the behavior. Then choose the primary type, its file and the smallest useful folder. The examples use Ordering; substitute the project's domain and role names.

## Naming and discovery diagnostics

Distinguish a missing catalog entry from a naming diagnostic. An incorrectly named service can still be discovered. A repository implementing the wrong interface can compile and be absent altogether. The application convention applies even when the host has not enabled diagnostics.

| Kind | Name to use | What to check |
| --- | --- | --- |
| `RequestDto` | `Command{Purpose}` or `Query{Purpose}` | Match the request's declared intent, not the HTTP verb. |
| `ApplicationRequestHandler` | `CommandHandler{Purpose}` or `QueryHandler{Purpose}` | Follow the intent of the handled request. |
| `Entity` | Business noun such as `Order` | The namespace contains `Entities`; a folder alone does not change a namespace. |
| `DomainService` | `Domain{Purpose}` | Name the coordinated operation, not a generic service container. |
| `Repository` | `Repository{Aggregate}` | Implement the exact `IRepository{Aggregate}` interface as well as the native contract. |
| `DomainEvent` | `Event{Fact}` | Name the fact, not the consumer or delivery mechanism. |
| `LocalEventHandler` | `LocalEventHandler{Purpose}` | The prefix describes local consumption. |
| `DistributedEventHandler` | `DistributedEventHandler{Purpose}` | Use the same prefix for a batch consumer. |
| `Configuration` | `Options{Purpose}` | Both application Startup and Managed definitions use this prefix. |
| `RecurringJob` | `Worker{Purpose}` | Reserve `Worker` for scheduled execution. |
| `TriggeredJob` | `Job{Purpose}` | Describe the independent run, not its trigger. |
| `CrudApplicationService` | `CrudService{Resource}` by default | With `AddWebApiCrud()`, check the configured service prefix before changing the derived route. |
| `Seeder` | `Seeder{Purpose}` | Name the preparation it finishes. |
| `HostedService` | `BackgroundService{Purpose}` or `HostedService{Purpose}` | The former applies to `BackgroundService` subclasses including `MoBackgroundService`; the latter to other `IHostedService` implementations. |
| `HttpApi` | Normally `{Subject}Controller` | Follow the project's HTTP convention; there is no built-in controller prefix. |

For requests, application handlers, seeders and hosted services the built-in prefix must have a purpose after it. `ICommandRequest` and `IQueryRequest` carry intent even with custom envelopes. A plain internal mediator request may use either prefix; its handler follows that name. This naming allowance does not publish a request or make a plain handler an application entry point.

For a missing repository, compare simple names literally: `RepositoryOrder` needs `IRepositoryOrder`, not `IOrderRepository`. For a reported violation, inspect `Naming.Enabled`, the global `Mode` and any rule in `Naming.Rules` replacing the default for that kind. Strict rejects a violation; Warning reports it. See `$monica-infra-web` → `references/building-block-catalog.md` for host diagnostics. Do not rename a framework option type to satisfy the application convention.

## Source files and co-location

Name each standalone file after the complete primary CLR type and declare that type first. A published approval command lives in `CommandApproveOrder.cs`; its handler lives in `CommandHandlerApproveOrder.cs`. A separate summary query belongs in `QueryGetOrder.cs`, not beside the command just because both use the same order identifier. Keep the prefix in search results, tabs and filenames.

Co-locate a type used exclusively by one building block as a separate declaration in its owner's file. A tightly coupled response may follow its published request. A role-local HTTP request and response may follow their handler; name the file after the handler in that case. Keep a hosted service's private input, buffer, state and finite work item with the service. Constructor injection or a DI registration alone does not require a new file.

When callers start sharing the same concept, move it to the common owner rather than importing another role's handler file or copying the type. For example, a second projection may share an order summary contract without sharing the tracked entity. Separate independently callable operations even if their DTOs happen to have identical fields. See [support types](adapters-and-support-types.md#facade-and-other-support-types) for mapping, helpers and Facades.

Distinguish source ownership from visibility. A response declared beside a published request can be public without deserving a separate folder. A buffer used by several producers can still belong to one continuous consumer when only that consumer opens and closes admission. Conversely, a private class that decides whether orders may ship is not merely file-local plumbing: put the decision on the aggregate or a named domain service.

## Placement and large-role topics

Use the same layout in a combined process and a split deployment. Read paths relative to `src/`: the core is `Domains/{Domain}/Domains.{Domain}/`, the role is `Domains/{Domain}/Roles.{Domain}[.{Purpose}]/`, and the default published language is `Shared/Platform.Protocol/PublishedLanguages/Domain{Domain}/`. The brackets denote an optional role suffix, not a literal folder.

| Owner | Folder | Put here |
| --- | --- | --- |
| Published language | `Requests/`, `Models/`, `Events/` | Published inputs, shared responses and EventBus facts respectively |
| Domain core | `Entities/`, `ValueObjects/`, `DomainServices/` | State owners, invariant values and coordinated business operations |
| Domain core | `Interfaces/` | Narrow business repository contracts |
| Domain core | `Repository/` | Concrete repositories, `DbContext` and EF mapping together |
| Role | `HandlersCommand/`, `HandlersQuery/` | Request handlers and any role-local HTTP-only contracts |
| Role | `HandlersEvent/`, `Subscribers/` | Event handlers and external subscription entry points respectively |
| Role | `CrudServices/`, `Controllers/` | Bounded CRUD and handwritten HTTP adapters |
| Role | `BackgroundWorkers/` or the adopted `Jobs/` | Scheduled and triggered execution |
| Role | `HostedServices/` | Continuous consumers and resource lifecycle owners |
| Core, role or host | `Configurations/` | Settings beside their consumer; whole-host settings feed `Composition/` |
| Migration project | `Migrations/Migrations.Domain{Domain}/` | Database migrations and snapshots |

Keep leaf folders flat by default. Prefer `HandlersEvent/DistributedEventHandlerOrderApproved.cs` over introducing a second `EventHandlers/` spelling or a directory per event. When a role has many handlers, keep the kind first and group by **one** business topic below it: `Roles.Ordering/HandlersCommand/Fulfillment/CommandHandlerReleaseOrder.cs`. Group queries independently. A matching request subfolder is unnecessary; published topics do not create another domain API. See [scaling a large solution](../../../monica-application/references/03-unified-architecture.md#scaling-a-large-solution) before splitting contract assemblies.

For example, `Requests.Fulfillment.QueryGetOrder` and `Requests.Reporting.QueryGetOrder` still compete for the same generated query method. Choose names that distinguish the business results, such as `QueryGetShipmentStatus` and `QueryGetOrderSummary`, rather than relying on namespace depth. Moving the handler between topic folders should not silently move its contract. Check the [request exposure](../templates/request.md) separately when reorganizing files.

Place a role-specific integration setting with that role, but keep a database setting needed by passive domain behavior with the core. Check [persisted identities](../templates/configuration.md#persisted-configuration-identity) before a rename. A different deployment assignment is not a reason to relocate the repository, copy contracts into a host or introduce a module per feature.

## Product specialization boundaries

Start with the native type. Prefer configuration for an existing switch and an existing extension point such as `IPersistencePolicy` for a policy. Inherit when a shared contract, consumed marker, state shape or lifecycle adaptation has real consumers. Compose independently varying capabilities through explicit dependencies. A thin base can be justified by a marker that callers inspect; shorter constructors, a naming alias or speculative reuse are insufficient.

Keep three names distinct. Preserve native names such as `DomainService`. Give reusable product types the project's identity and a specific capability, such as `{Product}Entity` or `{Product}EfRepository`. Keep concrete names business-oriented: `Order`, `RepositoryOrder`, `CommandHandlerApproveOrder`. Avoid `Our`, `My`, `Custom` and `Ex`. Reserve `Extensions` for actual extension methods, not a folder mixing DTOs, providers and startup code.

Keep an implementation with its sole domain or role consumer. Put genuinely shared technical adaptations in capability folders under `Platform.Infrastructure`, respecting [physical ownership](../../../monica-application/references/03-unified-architecture.md#physical-ownership). A shared EF base does not move a concrete repository there or widen its business interface. Inject only the capabilities the concrete type uses. Do not hide clocks, identity, events and repositories behind a common toolbox, service locator or second provider.

The project specification records an adopted family's consumers, rationale, differences, lifecycle and evidence. Adding a concrete member is ordinary implementation; proposing a new family or deviation requires [specification evolution](../../../monica-application/references/01-specification-evolution.md). A specialization does not establish another kind, role or execution framework. Verify the behavior that justified it, such as scoped repository identity, through `$monica-application-unit-testing`.

For a shared repository base, identify which policy all participating contexts need and which providers it supports. If only one repository needs a particular query or eager-loading graph, keep that variation on the concrete implementation. Do not push it into every consumer's contract.
