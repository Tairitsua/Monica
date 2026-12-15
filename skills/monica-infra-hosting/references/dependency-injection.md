# Conventional dependency injection and decoration

The diagnostics workbench and scoped `DependencyInjectionDiagnosticsFacade.GetSnapshotAsync()` require `DependencyInjection.View`. Register a host rule for inspection. Conventional registration and resolution work independently of operator access.

Within the host's `ConfigureTypeDiscovery(...)` scope, `monica.AddDependencyInjection()` requires a lifetime from `ITransientDependency`, `IScopedDependency`, `ISingletonDependency`, or an explicit attribute such as `[Dependency(ServiceLifetime.Scoped)]`. A bare `[Dependency]` supplies no lifetime.

## Conventional registration and ServiceBase

- Derive scoped or transient services from `ServiceBase` (`Monica.Core.DependencyInjection.Abstractions` in `Monica.Core`) for lazily resolved `Logger` (categorized by concrete type) once activated.
- Prefer constructor injection. Framework services using `ICachedServiceProvider` share one resolution per scope, type and key. Missing services return `null` for optional lookups and throw for required lookups in either order.
- **Missing service troubleshooting:** verify assembly discovery scope, concrete class modifier, and lifetime marker/attribute before manually registering duplicates.

## Diagnostics and workbench

- Call `monica.AddDependencyInjection().EnableAutoRegistrationDiagnostics()` to capture a startup registration snapshot (`DependencyInjectionDiagnosticsFacade`); `EnableAutoRegistrationLogging()` separately turns on per-type startup logs (disabled by default).
- In a shell Web host, `monica.AddDependencyInjectionUI()` (package `Monica.Core.UI`) exposes `/dependency-injection` (conventional findings and registration order) and `/dependency-injection/services` (grouped by exact service type and key). The workbench inspects descriptors without resolving services or validating constructor graphs; warning/error counts reflect convention diagnostics, not host health.

## Interface decoration

There is no production `AddDynamicProxy()` module. `IServiceCollection.DecorateInterfaceProxy<TInterface, TDecorator>()` (and `TryDecorateInterfaceProxy`) lives in `Monica.Experimental` as an explicit opt-in for registered interfaces. For cross-cutting execution policies, prefer the typed execution pipeline in `$monica-infra-execution` (`references/execution-pipeline.md`). For host lifecycle, see [host composition](host-composition.md).
