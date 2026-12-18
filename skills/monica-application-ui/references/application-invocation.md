# Application Invocation

UI and application services consume the same `[ApplicationContract]` interfaces from Protocol. The generated client manages operation scope and selects local execution or a remote receiver. Inject the interface into the page or its presentation service.

## Published contracts and adapters

Configure [client registration and routing](../../monica-infra-execution/references/invocation.md) in the host. In the Ordering example, the page injects `IOrderingCommandApi` and `IOrderingQueryApi` and calls their methods with a Protocol input DTO and cancellation token. Operation implementations use those same interfaces to call other published operations.

## Same-process Interactive Server

Compose `AddApplicationUI()`, `AddApplicationModel(...)` and `AddApplicationInvocation()` in the business host. Include Protocol and the local domain core and role assemblies in the [application model composition](../../monica-infra-hosting/references/application-model.md). Use `AddApplicationEndpoints()` when the host also receives HTTP calls. `AddApplicationUI()` adds application execution and UI hosting. Select the Shell, persistence and `AddUnitOfWork()` as separate features.

Caller identity comes from the live circuit or request. See [caller context and authority](../../monica-infra-execution/references/caller-context-and-authority.md) for circuit and prerender behavior. Await operations and pass the page's cancellation token. Put work that must commit together in a single backend command.

## Validation, failures and cancellation

Configure [host access policies](../../monica-infra-web/references/access-control.md) for each protected operation. Page visibility and button state guide the user through permitted actions.

The application pipeline validates declared input DTOs recursively with DataAnnotations and `IValidatableObject`. Form validation gives immediate feedback. Domain invariants remain with their domain owners.

Inspect the [public result](../../monica-infra-execution/references/results.md) before updating a view model. Return materialized DTOs from application operations. Cancellation can arrive after a write has committed.

Keep circuit state scoped to presentation. Resolve an application contract interface for each named business action and let its generated client own the operation lifetime.

## Remote presentation

An independently deployed server UI uses the same Protocol interfaces and configures the HTTP destination and caller credentials. The backend maps its active role's matching operations and authorizes calls. The server UI can run with Protocol and the compiled application catalog. Browser-executed clients need a browser-compatible contract and transport.
