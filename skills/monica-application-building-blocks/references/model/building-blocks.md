# What counts as a building block?

Monica discovers a building block from a concrete type's contract, not its name, DI registration or descriptive metadata. A **kind** classifies responsibility. A **role** groups application behavior for placement. A request, event or configuration can be a building block without executing anything. Use the [composition guide](../scenarios/composition-by-semantics.md) to select only the responsibilities the feature needs.

## The 15 discoverable kinds

Runtime and source catalogs assign one primary kind to each eligible type. These are the discovery contracts and the usual application shapes, not a requirement to implement every row.

| Kind | Recognized contract | Responsibility |
| --- | --- | --- |
| `RequestDto` | `IResultRequestBase` or `IRequest<TResponse>`; normally `ICommand` or `IQuery<TData>` families | Name the input and result of a use case |
| `ApplicationRequestHandler` | `ApplicationRequestHandler<TRequest, TResponse>` or a concrete specialization | Orchestrate execution and return the complete response |
| `Entity` | `IEntity`, normally through `Entity<TKey>` | Protect identity, state and transitions |
| `DomainService` | `DomainService` | Coordinate a domain rule across objects |
| `Repository` | Repository contract plus the exact `I{ImplementationClassName}` interface | Load tracked state, stage changes and project reads |
| `DomainEvent` | EventBus `IDomainEvent`, normally an application subclass of `DomainEvent` | Describe a published fact |
| `LocalEventHandler` | `ILocalEventHandler<TEvent>` | React in process |
| `DistributedEventHandler` | `IDistributedEventHandler<TEvent>` or `IDistributedBatchEventHandler<TEvent>` | Process distributed deliveries individually or in groups |
| `Configuration` | Direct `[Configuration]` declaration | Describe Startup or Managed settings |
| `RecurringJob` | `RecurringJob` | Run on a schedule |
| `TriggeredJob` | `TriggeredJob<TArgs>` | Run independently with typed arguments |
| `CrudApplicationService` | `ApplicationService` plus `ICrudApplicationService`, normally through `CrudService<…>` | Adapt bounded resource operations |
| `Seeder` | `ISeeder`, normally `SeederBase` | Complete finite startup preparation |
| `HostedService` | `IHostedService`, including `MoHostedService` and `MoBackgroundService` | Own resource lifetime or a continuous loop |
| `HttpApi` | Non-CRUD `ControllerBase`, including generated mediated controllers | Adapt HTTP transport |

## Discovery is not coverage

If a type is missing, check assembly scope, the contract above and any direct `[ExcludeFromBusinessTypeDiscovery]` first. Neither that exclusion nor `[Configuration]` flows to derived types. A plain internal `IRequestHandler` is not an application handler even when its request is discoverable. A batch subscription is not an additional kind. See [naming diagnostics](naming-and-placement.md#naming-and-discovery-diagnostics) and [adapters and support types](adapters-and-support-types.md).

If the unit is present but lacks context, fix the [metadata or requirement gap](metadata-and-requirements.md) on that concrete application type. `[BuildingBlockMetadata]` describes an eligible type; it cannot promote a helper, prove execution or authorize a design. Leave generated types to their generator. For host discovery and dashboard interpretation see `$monica-infra-web` → `references/building-block-catalog.md`.
