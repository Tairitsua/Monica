# Conventional dependency injection and decoration

The diagnostics workbench and scoped `DependencyInjectionDiagnosticsFacade.GetSnapshotAsync()` require `DependencyInjection.View`. Register a host rule for inspection. Conventional registration and resolution work independently of operator access.

Within the host's `ConfigureTypeDiscovery(...)` scope, `monica.AddDependencyInjection()` requires a lifetime from `ITransientDependency`, `IScopedDependency`, `ISingletonDependency`, or an explicit attribute such as `[Dependency(ServiceLifetime.Scoped)]`. A bare `[Dependency]` supplies no lifetime.

## Constructor injection and lifetime

`ApplicationService`, `DomainService` and `EventHandlerBase` default to transient registration. Declare dependencies on concrete constructors, including `ILogger<TConcrete>` only when logging. Scoped and singleton interfaces forward to the same exposed implementation under the same key.

For missing registrations, check discovery scope, concrete type, lifetime and exposed services before registering duplicates.

## Scoped infrastructure cache

Reserve explicit constructor injection of `ICachedServiceProvider` (`Monica.Core.DependencyInjection.Abstractions`) for extensible infrastructure such as `RepositoryDbContext`, `ApiClient` and `CrudService`. Never use it for implicit `Logger` access or business dependencies.

The cache reuses results by type and key within one scope, **including transient services**. Missing optional lookups return `null` and required lookups throw in either order. Never capture the cache in a singleton or carry it into background work across scopes.

## Diagnostics and workbench

- Call `monica.AddDependencyInjection().EnableAutoRegistrationDiagnostics()` to capture a startup registration snapshot (`DependencyInjectionDiagnosticsFacade`); `EnableAutoRegistrationLogging()` separately turns on per-type startup logs (disabled by default).
- In a Web host, register `monica.AddDependencyInjectionUI()` (package `Monica.Core.UI`) and grant `DependencyInjection.View` to diagnostics readers. Console provides the workbench with or without `monica.AddUIShell()`. Its two routes are `/dependency-injection` (conventional findings and registration order) and `/dependency-injection/services` (grouped by exact service type and key). The workbench inspects descriptors without resolving services or validating constructor graphs; warning/error counts reflect convention diagnostics, not host health.

## Interface decoration

There is no production `AddDynamicProxy()` module. `IServiceCollection.DecorateInterfaceProxy<TInterface, TDecorator>()` (and `TryDecorateInterfaceProxy`) lives in `Monica.Experimental` as an explicit opt-in for registered interfaces. For cross-cutting execution policies, prefer the typed execution pipeline in `$monica-infra-execution` (`references/execution-pipeline.md`). For host lifecycle, see [host composition](host-composition.md).
