# Naming and placement

First identify the [discovered kind](building-blocks.md) and the domain or role that owns the behavior. Then choose the primary type, its file and the smallest useful folder. The examples use Ordering; substitute the project's domain and role names.

## Naming and discovery diagnostics

Distinguish a missing catalog entry from a naming diagnostic. An incorrectly named service can still be discovered. A repository implementing the wrong interface can compile and be absent altogether. The application convention applies even when the host has not enabled diagnostics.

| Kind | Name to use | What to check |
| --- | --- | --- |
| `ApplicationContract` | `IContract{Subject}` | Group related methods for one owning role. |
| `Operation` | `Operation{Subject}` | Name the business responsibility of the role implementation. |
| `Entity` | Business noun such as `Order` | The namespace contains `Entities`; a folder alone does not change a namespace. |
| `DomainService` | `Domain{Purpose}` | Name the coordinated operation, not a generic service container. |
| `Repository` | `Repository{Aggregate}` | Implement the exact `IRepository{Aggregate}` interface as well as the native contract. |
| `DomainEvent` | `Event{Fact}` | Name the fact, not the consumer or delivery mechanism. |
| `LocalEventHandler` | `LocalEventHandler{Purpose}` | The prefix describes local consumption. |
| `DistributedEventHandler` | `DistributedEventHandler{Purpose}` | Use the same prefix for a batch consumer. |
| `Configuration` | `Options{Purpose}` | Both application Startup and Managed definitions use this prefix. |
| `RecurringJob` | `Worker{Purpose}` | Reserve `Worker` for scheduled execution. |
| `TriggeredJob` | `Job{Purpose}` | Describe the independent run, not its trigger. |
| `Seeder` | `Seeder{Purpose}` | Name the preparation it finishes. |
| `HostedService` | `BackgroundService{Purpose}` or `HostedService{Purpose}` | The former applies to `BackgroundService` subclasses including `MoBackgroundService`; the latter to other `IHostedService` implementations. |

A DTO describes data. Use names such as `InputApproveOrder` or `OrderSummary`. Declare intent on the operation method using `[CommandOperation]` or `[QueryOperation]`.

For a missing repository, compare simple names literally: `RepositoryOrder` needs `IRepositoryOrder`, not `IOrderRepository`. For a reported violation, inspect `Naming.Enabled`, the global `Mode` and any rule in `Naming.Rules` replacing the default for that kind. Strict rejects a violation; Warning reports it. See `$monica-infra-web` → `references/building-block-catalog.md` for host diagnostics. Do not rename a framework option type to satisfy the application convention.

## Source files and co-location

Name the file after its primary type. Put `IContractOrders` in `IContractOrders.cs` and its role implementation in `OperationOrders.cs`. Keep a DTO beside the method or type that owns it while it serves one operation. Move a shared shape to the common published language `Models/` folder when callers share the concept.

Give separately callable methods individual operation identities even when their input shapes match. Preserve public operation IDs when required by pinning the ID on the intent attribute. See [application contracts](../templates/application-contract.md) and [support types](adapters-and-support-types.md#facade-and-other-support-types).

## Placement and large-role topics

Use the same layout in a combined process and a split deployment. Read paths relative to `src/`: the core is `Domains/{Domain}/Domains.{Domain}/`, the role is `Domains/{Domain}/Roles.{Domain}[.{Purpose}]/`, and the default published language is `Shared/Platform.Protocol/PublishedLanguages/Domain{Domain}/`. The brackets denote an optional role suffix, not a literal folder.

| Owner | Folder | Put here |
| --- | --- | --- |
| Published language | `Contracts/`, `Models/`, `Events/` | Shared methods, shared data shapes and EventBus facts |
| Domain core | `Entities/`, `ValueObjects/`, `DomainServices/` | State owners, invariant values and coordinated business operations |
| Domain core | `Interfaces/` | Narrow business repository contracts |
| Domain core | `Repository/` | Concrete repositories, `DbContext` and EF mapping together |
| Role | `Operations/` | Operation implementations and operation-specific DTOs |
| Role | `HandlersEvent/`, `Subscribers/` | Event handlers and external subscription entry points respectively |
| Role | `BackgroundWorkers/` or the adopted `Jobs/` | Scheduled and triggered execution |
| Role | `HostedServices/` | Continuous consumers and resource lifecycle owners |
| Core, role or host | `Configurations/` | Settings beside their consumer; whole-host settings feed `Composition/` |
| Migration project | `Migrations/Migrations.Domain{Domain}/` | Database migrations and snapshots |

Keep leaf folders flat by default. Group a large role by one business topic below the kind, for example `Roles.Ordering/Operations/Fulfillment/OperationReleaseOrders.cs`. A type that implements a shared interface can also declare role-local HTTP methods. Preserve the contract owner and operation identity when reorganizing. See [scaling a large solution](../../../monica-application/references/03-unified-architecture.md#scaling-a-large-solution).

Place a role-specific integration setting with that role, but keep a database setting needed by passive domain behavior with the core. Check [persisted identities](../templates/configuration.md#persisted-configuration-identity) before a rename. A different deployment assignment is not a reason to relocate the repository, copy contracts into a host or introduce a module per feature.

## Product specialization boundaries

Start with the native type. Prefer configuration for an existing switch and an existing extension point such as `IPersistencePolicy` for a policy. Inherit when a shared contract, consumed marker, state shape or lifecycle adaptation has real consumers. Compose independently varying capabilities through explicit dependencies. A thin base can be justified by a marker that callers inspect; shorter constructors, a naming alias or speculative reuse are insufficient.

Keep three names distinct. Preserve native names such as `DomainService`. Give reusable product types the project's identity and a specific capability, such as `{Product}Entity` or `{Product}EfRepository`. Keep concrete names business-oriented: `Order`, `RepositoryOrder`, `OperationOrders`. Avoid `Our`, `My`, `Custom` and `Ex`. Reserve `Extensions` for actual extension methods, not a folder mixing DTOs, providers and startup code.

Keep an implementation with its sole domain or role consumer. Put genuinely shared technical adaptations in capability folders under `Platform.Infrastructure`, respecting [physical ownership](../../../monica-application/references/03-unified-architecture.md#physical-ownership). A shared EF base does not move a concrete repository there or widen its business interface. Inject only the capabilities the concrete type uses. Do not hide clocks, identity, events and repositories behind a common toolbox, service locator or second provider.

The project specification records an adopted family's consumers, rationale, differences, lifecycle and evidence. Adding a concrete member is ordinary implementation; proposing a new family or deviation requires [specification evolution](../../../monica-application/references/01-specification-evolution.md). A specialization does not establish another kind, role or execution framework. Verify the behavior that justified it, such as scoped repository identity, through `$monica-application-unit-testing`.

For a shared repository base, identify which policy all participating contexts need and which providers it supports. If only one repository needs a particular query or eager-loading graph, keep that variation on the concrete implementation. Do not push it into every consumer's contract.
