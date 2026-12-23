# Dependency injection and container diagnostics

## Constructor injection and lifetime

Register ordinary services on the owning domain, role or host `IServiceCollection`. Specify contracts, lifetimes and keys explicitly, e.g. `services.AddScoped<IReportReader, ReportReader>()`. Each descriptor owns disposal. Share a scoped dependency instead of returning one disposable from several factories.

Enable the module that registers each building block. Check [assembly discovery](host-composition.md#select-discovery-and-http-exposure) when a type is missing.

| Module | Default registration |
| --- | --- |
| `AddRepository()` | Scoped, non-generic custom repositories and their domain repository interfaces. [DbContext stores](../../monica-infra-persistence/references/repositories.md) have separate registrations. |
| `AddApplication()` | Transient concrete `DomainService` classes and the service contracts declared on them. |
| `AddApplicationModel()` | Scoped contract clients and private keyed activation for generated execution bindings. |
| `AddEventBus()` | Transient concrete event handlers and their local, distributed or batch contracts. One class can implement multiple delivery interfaces. The shared `IEventHandler` marker alone registers no service. |
| `AddApplicationInvocation()` | The invoker for generated clients, including authority-aware local or remote routing. |

Explicit registrations made before discovery take precedence for single-service defaults. For an override, register the exact contract that the caller requests. A service and its separately registered implementation can yield distinct instances even in one scope. Never register operation implementations or their contract interfaces as ordinary services.

## Service resolution

Inject business dependencies directly. A transient registration produces a new instance per resolution. For reuse within one scope, register the service as scoped. This applies equally to keyed services. Do not capture scoped dependencies in singletons or background work.

## Diagnostics and workbench

`monica.AddDependencyInjection()` opts into `DependencyInjectionDiagnosticsFacade`. The first authorized call to `GetSnapshotAsync()` captures the final service collection in registration order. Register a host access rule for `DependencyInjection.View`. Inspection never resolves a service or invokes a factory. It cannot establish whether constructors will succeed.

In a Web host, register `monica.AddDependencyInjectionUI()` from `Monica.Core.UI` and grant `DependencyInjection.View` to diagnostics readers. Console provides the workbench with or without `monica.AddUIShell()`. Its two routes are `/dependency-injection` (registration overview) and `/dependency-injection/services` (grouped by exact service type and key). Inspect lifetimes, implementation kinds, service keys and registrations that share a service identity. For a single service lookup the last applicable registration wins. An enumeration can intentionally include several. Keys with identical display text can represent different identities.

## Interface decoration

`IServiceCollection.DecorateInterfaceProxy<TInterface, TDecorator>()` (and `TryDecorateInterfaceProxy`) lives in `Monica.Experimental` as an explicit opt-in for registered interfaces. For cross-cutting execution policies, prefer the typed execution pipeline in `$monica-infra-execution` (`references/execution-pipeline.md`). For host lifecycle, see [host composition](host-composition.md).
