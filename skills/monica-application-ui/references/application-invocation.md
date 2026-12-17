# Application Invocation

`ApplicationRequestHandler` belongs to `Monica.Application.Abstractions`; `IQuery<TData>` and `ICommand<TData>`/`ICommand` belong to `Monica.ApplicationModel.Abstractions`. UI and application services consume the same generated `I{Domain}CommandApi` and `I{Domain}QueryApi` contracts from Protocol. Do not introduce a per-page forwarding Facade or another generic business-facing dispatch interface.

## Published contracts and adapters

Keep page code independent of delivery. Select [API generation and registration](../../monica-infra-execution/references/invocation.md) in the host and contract projects, not in a component. UI injects `IOrderingCommandApi` or `IOrderingQueryApi` and calls the named method with a Protocol request and cancellation token. The generated Local implementation delegates to invocation infrastructure; application handlers use the same interfaces for published cross-domain operations.

## Same-process Interactive Server

Compose `AddApplicationUI()`, `AddApplicationModel(...)` and `AddApplicationInvocation()` in the native business Host. Configure discovery to retain Protocol, the catalog where used, and actual local domain cores and role assemblies. AddWebApi serves the selected role receivers. See [application model composition](../../monica-infra-hosting/references/application-model.md). `AddApplicationUI` requires the application execution and UI hosting modules, without adding the default Shell. Persistence and `AddUnitOfWork()` remain explicit host choices.

Do not cache the principal at page creation or put identity in a form DTO. See [caller context and authority](../../monica-infra-execution/references/caller-context-and-authority.md) for circuit and prerender behavior. Await operations and pass the page's cancellation token. Multiple UI calls are not one atomic operation; put atomic orchestration in a single backend use case.

## Validation, failures and cancellation

`AddApplication()` composes mediator dispatch, domain services, scoped service caching, authorization and DataAnnotations input validation without HTTP endpoints. Configure [host access policies](../../monica-infra-web/references/access-control.md) rather than relying on button visibility.

Validate request DataAnnotations and `IValidatableObject` at the application boundary. `[ValidateChildren]` explicitly traverses nested contracts. Form validation is feedback, not authoritative validation; malformed JSON and HTTP binding remain adapter concerns. Domain invariants remain in the domain.

Inspect the [public result](../../monica-infra-execution/references/results.md) before adopting a view model. Cancellation does not prove that a write rolled back. Return materialized DTOs, not entities, deferred queries or scope-owned services.

Do not inject handlers, repositories, DbContexts or UnitOfWork managers into circuit state. Inject generated interfaces rather than concrete LocalApiClient implementations. Their infrastructure boundary owns operation lifetimes.

## Remote presentation

An independently deployed server UI without handlers uses the existing explicit ApplicationApiGenerationConfig HTTP callers from the same Protocol interfaces and configures the HTTP registration provider. It need not own handlers or publish receivers. The backend must publish the matching operations and enforce authorization; define authentication propagation explicitly. A business Host retains eligible Local calls and publishes only included active receivers. A selective server host may instead reference Protocol and the build-generated lightweight catalog without backend implementations; this is not arbitrary runtime manifest loading. Browser-executed clients need a separate compatible contract/dependency profile; these server libraries do not establish WebAssembly compatibility.
