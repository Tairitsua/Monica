# Dependency injection and container diagnostics

## Constructor injection and lifetime

Register ordinary services on the owning domain, role or host `IServiceCollection`. Specify contracts, lifetimes and keys explicitly, e.g. `services.AddSingleton<IRepositoryOrder, RepositoryOrder>()`. Each descriptor owns disposal. Share a scoped dependency instead of returning one disposable from several factories.

Include the assembly through `ConfigureTypeDiscovery(...)` and enable the module that registers each building block.

| Module | Default registration |
| --- | --- |
| `AddRepository()` | Scoped, non-generic custom repositories and their domain repository interfaces. [DbContext stores](../../monica-infra-persistence/references/repositories.md) have separate registrations. |
| `AddApplication()` | Transient concrete `DomainService` classes and the service contracts declared on them. |
| `AddMediator()` | Transient request handlers by concrete type and `IRequestHandler<TRequest,TResponse>`. |
| `AddEventBus()` | Transient concrete event handlers and their local, distributed or batch contracts. Multiple handlers may consume a payload. |
| `AddAutoControllers()` and `AddWebApiCrud()` | Transient discovered MVC controllers and CRUD services by concrete type, including generated receivers. |

Explicit registrations made before discovery take precedence for single-service defaults. For an override, register the exact contract that the caller requests. A service and its separately registered implementation can yield distinct instances even in one scope. Deriving from `ApplicationService` alone creates no registration.

## Scoped infrastructure cache

Reserve explicit constructor injection of `ICachedServiceProvider` (`Monica.Core.DependencyInjection.Abstractions`) for extensible infrastructure such as `RepositoryDbContext`, `ApiClient` and `CrudService`. Never use it for implicit `Logger` access or business dependencies.

The cache reuses results by type and key within one scope, **including transient services**. Missing optional lookups return `null` and required lookups throw in either order. Never capture the cache in a singleton or carry it into background work across scopes.

## Diagnostics and workbench

`monica.AddDependencyInjection()` provides the scoped cache and `DependencyInjectionDiagnosticsFacade`. The first authorized call to `GetSnapshotAsync()` captures the final service collection in registration order. Register a host access rule for `DependencyInjection.View`. Inspection never resolves a service or invokes a factory. It cannot establish whether constructors will succeed.

In a Web host, register `monica.AddDependencyInjectionUI()` from `Monica.Core.UI` and grant `DependencyInjection.View` to diagnostics readers. Console provides the workbench with or without `monica.AddUIShell()`. Its two routes are `/dependency-injection` (registration overview) and `/dependency-injection/services` (grouped by exact service type and key). Inspect lifetimes, implementation kinds, service keys and registrations that share a service identity. For a single service lookup the last applicable registration wins. An enumeration can intentionally include several. Keys with identical display text can represent different identities.

## Interface decoration

There is no production `AddDynamicProxy()` module. `IServiceCollection.DecorateInterfaceProxy<TInterface, TDecorator>()` (and `TryDecorateInterfaceProxy`) lives in `Monica.Experimental` as an explicit opt-in for registered interfaces. For cross-cutting execution policies, prefer the typed execution pipeline in `$monica-infra-execution` (`references/execution-pipeline.md`). For host lifecycle, see [host composition](host-composition.md).
