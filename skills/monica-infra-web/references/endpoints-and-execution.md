# Publish and diagnose HTTP endpoints

`AddWebApi()` includes `monica.AddAutoControllers(configure?)` for concrete MVC controllers and generated request receivers. Neither registration requires a repository. Include the role implementation and request assemblies in the host's type discovery.

`monica.AddWebApiCrud(configure?, configureCrud?)` adds `ICrudApplicationService` discovery, AutoControllers, repositories and EF Core ModelQuery translation. CRUD contributes collection and stream descriptions when OpenAPI is enabled, without requiring Swagger. Invalid CRUD options fail composition with `OptionsValidationException`.

## Transport-independent application calls

Declare the HTTP method, relative route and binding on the request with `[ApiEndpoint]`. The application host generates receivers for operations it implements locally. A remote destination does not publish a forwarding endpoint. For caller generation, private HTTP contracts and standalone hosts, see [API generation and registration](../../monica-infra-execution/references/invocation.md).

Generated HTTP receivers dispatch through the framework pipeline. Application callers, including handwritten controllers, use the owning domain's generated API. The request declares its exact response type. Ordinary handlers use `Result` or `Result<T>`. Published custom responses must meet the [generated API envelope contract](../../monica-infra-execution/references/invocation.md#contract-and-generation-ownership). A failed HTTP response alone does not request rollback. See [business outcomes and explicit abort](../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort).

## Typed CRUD services

For the resource implementation, action signatures and default verbs, see [typed CRUD services](typed-crud.md). If the expected route is missing, check assembly discovery and the `ICrudApplicationService` marker first. Then inspect the generated controller name. WebApiCrud strips the case-sensitive `CrudControllerOption.ServiceNamePrefix` (default `CrudService`). A prefix mismatch logs a warning and uses the full CLR service name.

In a host serving multiple local domains, `AddWebApiCrud(configureCrud: options => options.RoutePath = "api/v1/{domain}")` expands the domain token from each concrete controller assembly's declared owner. For example, the resource can appear at `api/v1/Ordering/order`. An unowned controller using the token fails composition. The default prefix is `api/v1/[controller]`. An explicit controller route overrides it.

## Role-owned endpoint admission

| HTTP observation | What to check |
| --- | --- |
| Expected route absent | Verify the host contains the implementation and its role is active. MVC selects generated receiver actions individually, including when actions share a controller. Inactive role-owned CRUD services and handwritten controllers are excluded too. |
| Authorized request receives 503 | An assigned, quarantined role keeps its route. Admission returns the host's configured 503 envelope before MVC model binding or controller activation. Quarantine affects new admissions and lets work already executing finish. |
| A role-owned Minimal API receives 503 | The module's `UseEndpoints` helper or `WithMonicaEndpoint()` applies the gate before parameter binding. The role comes from the handler type or the contributing Monica module. See [startup fault policy](../../monica-infra-hosting/references/application-model.md#startup-fault-policy). |
| Route exists but is missing from a Swagger document | Check API Explorer visibility and [document assignment](api-documentation-and-visibility.md). |
| Route executes but an expected behavior is missing | Inspect the [execution pipeline plan](../../monica-infra-execution/references/execution-pipeline.md). |

Each refusing gate records one [quarantined HTTP request](../../monica-infra-observability/references/opentelemetry-metrics.md#application-role-isolation). The reference application declares an HTTP operation in `examples/Monica.ReferenceApplication/src/Shared/Platform.Protocol/PublishedLanguages/DomainOrdering/Requests/QueryGetOrders.cs`.
