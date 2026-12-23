# Naming and placement

First identify the [discovered kind](building-blocks.md) and the domain or role that owns the behavior. Then choose the primary type, its file and the smallest useful folder. The examples use Ordering; substitute the project's domain and role names.

## Naming and discovery diagnostics

Distinguish a missing catalog entry from a naming diagnostic. Discovery checks the contract first. Naming rules run on the discovered implementation. The application convention applies even when the host has not enabled diagnostics.

| Kind | Name to use | What to check |
| --- | --- | --- |
| `ApplicationContract` | `I{Domain}CommandApi` or `I{Domain}QueryApi` | Add an interface only when a typed caller needs it. |
| `CommandHandler` | `CommandHandler{Action}` | One public `{Action}Async` method. |
| `QueryHandler` | `QueryHandler{Action}` | One public `{Action}Async` method. |
| `ResourceService` | `Resource{Subject}` | Mark every public action with intent and route. |
| `Entity` | Business noun such as `Order` | The namespace contains `Entities`; a folder alone does not change a namespace. |
| `DomainService` | `DomainService{Purpose}` | Name the coordinated operation, not a generic service container. |
| `Repository` | `Repository{Aggregate}` | Use `IRepository{Aggregate}` for a domain interface when needed. |
| `DomainEvent` | `Event{Fact}` | Name the fact, not the consumer or delivery mechanism. |
| `LocalEventHandler` | `LocalEventHandler{Purpose}` | The prefix describes local consumption. |
| `DistributedEventHandler` | `DistributedEventHandler{Purpose}` | Use the same prefix for a batch consumer. |
| `Configuration` | `Options{Purpose}` | Both application Startup and Managed definitions use this prefix. |
| `IJob` with `CronSchedule` | `Worker{Purpose}` | Reserve `Worker` for scheduled execution. |
| `IJob` or `IJob<TArgs>` without a schedule | `Job{Purpose}` | Describe the independent run, not its trigger. |
| `Seeder` | `Seeder{Purpose}` | Name the preparation it finishes. |
| `HostedService` | `BackgroundService{Purpose}` or `HostedService{Purpose}` | The former applies to `BackgroundService` subclasses including `MoBackgroundService`; the latter to other `IHostedService` implementations. |

A DTO describes data. Use names such as `InputApproveOrder` or `OrderSummary`. Command and query handlers derive intent from their base class. Event handlers declare delivery through their interfaces. Use `[CommandOperation]` or `[QueryOperation]` for each resource method.

For a missing repository, verify the assembly scope and the closed `IRepository<TEntity>` contract. For a reported violation, inspect `Naming.Enabled`, the global `Mode` and any rule in `Naming.Rules` replacing the default for that kind. Strict rejects a violation; Warning reports it. See `$monica-infra-web` → `references/building-block-catalog.md` for host diagnostics. Do not rename a framework option type to satisfy the application convention.

## Source files and co-location

Name the file after its primary type. Put `IOrderingCommandApi` in `IOrderingCommandApi.cs` and each action in its own file, such as `CommandHandlerApproveOrder.cs`. Keep a DTO beside the method or type that owns it while it serves one operation. Move a shared shape to the common published language `Models/` folder when callers share the concept.

Give separately callable methods individual operation identities even when their input shapes match. When renaming a published method, follow the [operation ID rules](../../../monica-infra-execution/references/invocation.md#contract-and-generation-ownership). See [application contracts](../templates/application-contract.md) and [support types](adapters-and-support-types.md#facade-and-other-support-types).

## Placement and large-role topics

Use the same folders for combined and split hosts. Start at `src/Domains/{Domain}/` and choose the behavior owner. Create the folders you actually use.

| Owner | Folder | Contents |
| --- | --- | --- |
| `Shared/Platform.Protocol/` | `Application/` | Domain IDs and stable role constants |
| Protocol | `Domains/{Domain}/` | Typed interfaces at the root, shared `Models/` and published `Events/` |
| `Domains.{Domain}/` | `Entities/`, `ValueObjects/`, `DomainServices/`, `DomainEvents/` | State, rules and reactions within the writer transaction |
| Domain core | `Repositories/`, `Persistence/` | Repository interface and implementation together, contexts and mappings separately |
| Domain core | `Mappers/`, `Configurations/`, `Registration/` | Shared conversions, options and registration |
| `Roles.{Domain}[.{Purpose}]/` | `Commands/`, `Queries/`, `Resources/` | One entry file per handler or resource |
| Role | `EventHandlers/`, `Jobs/`, `HostedServices/`, `Seeders/` | Bus subscribers, jobs, continuous services and finite preparation |
| Role | `Channels/`, `Hubs/`, `Configurations/`, `Registration/` | Adapters, private settings and composition |

Keep the kind directories flat. Follow requirement links and the generated call graph for business workflows that cross roles. When moving existing code, audit operation IDs, job keys, configuration keys, event wire names and local outbox targets before changing CLR names. See [scaling a large solution](../../../monica-application/references/03-unified-architecture.md#scaling-a-large-solution).

## Product specialization boundaries

Start with the native type. Prefer configuration for an existing switch and an existing extension point such as `IPersistencePolicy` for a policy. Inherit when a shared contract, consumed marker, state shape or lifecycle adaptation has real consumers. Compose independently varying capabilities through explicit dependencies. A thin base can be justified by a marker that callers inspect; shorter constructors, a naming alias or speculative reuse are insufficient.

Keep three names distinct. Preserve native names such as `DomainService`. Give reusable product types the project's identity and a specific capability, such as `{Product}Entity` or `{Product}EfRepository`. Keep concrete names business-oriented: `Order`, `RepositoryOrder`, `CommandHandlerApproveOrder`. Avoid `Our`, `My`, `Custom` and `Ex`. Reserve `Extensions` for actual extension methods, not a folder mixing DTOs, providers and startup code.

Keep an implementation with its sole domain or role consumer. Put genuinely shared technical adaptations in capability folders under `Platform.Infrastructure`, respecting [physical ownership](../../../monica-application/references/03-unified-architecture.md#physical-ownership). A shared EF base does not move a concrete repository there or widen its business interface. Inject only the capabilities the concrete type uses. Do not hide clocks, identity, events and repositories behind a common toolbox, service locator or second provider.

The project specification records an adopted family's consumers, rationale, differences, lifecycle and evidence. Adding a concrete member is ordinary implementation; proposing a new family or deviation requires [specification evolution](../../../monica-application/references/01-specification-evolution.md). A specialization does not establish another kind, role or execution framework. Verify the behavior that justified it, such as scoped repository identity, through `$monica-application-unit-testing`.

For a shared repository base, identify which policy all participating contexts need and which providers it supports. If only one repository needs a particular query or eager-loading graph, keep that variation on the concrete implementation. Do not push it into every consumer's contract.
