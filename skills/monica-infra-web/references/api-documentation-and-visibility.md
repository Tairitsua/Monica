# API documentation and endpoint visibility

`AddSwagger()` may be registered directly; `AddWebApi()` already requires it. It uses the first-party `Microsoft.AspNetCore.OpenApi` generator with OpenAPI 3.0 and exposes headless JSON documents. The primary business document defaults to `v1`; a separate Monica framework document is enabled by default. With `AddApplicationModel()`, it also registers `role.<roleId>` for each selected, locally available role, titled with that role ID. Empty role documents remain available so the selector reflects the host's explicit topology. Hosts without an application model retain the business/framework defaults.

HTTP operations populate documents through mapped API Explorer descriptions. Generated application receiver actions resolve their request through the compiled operation ownership, so a single domain controller can contribute operations to several role documents. Local request endpoints, auto-CRUD and manual controllers use the concrete controller assembly's role; inherited framework or domain methods do not change that owner. Minimal handlers use their actual method assembly when API Explorer supplies it. Documentation never activates a remote role or creates a receiver.

`[ApplicationOperation]` receivers set `ApiExplorerSettings(IgnoreApi = true)` and do not participate in public, role or Monica documents. Verify the mapped API Explorer descriptions and each generated JSON document: neither the reserved internal paths nor schemas used exclusively by internal operations should appear. A shared DTO used by `[HttpEndpoint]` can still be public. Hiding a path is not authorization; configure [internal transport admission](endpoints-and-execution.md#role-owned-endpoint-admission).

SignalR Swagger scans Monica's native SignalR annotations to generate synthetic method descriptions separately from HTTP API Explorer. Monica routes concrete hubs using `HubMetadata.HubType`, so inherited methods retain their concrete hub's role and disabled roles contribute no hub operations or schemas. Public hub document selectors and native overrides remain available; global candidate document selection intersects native ownership. Annotated interfaces and non-hub descriptions use candidate selection outside concrete-hub role routing. See SignalR Swagger descriptions (`$monica-infra-messaging` → `references/signalr.md#swagger-descriptions`) for selection and scan constraints.

`AdditionalDocuments` adds more named documents. Names must be unique across configured, role and extension-added documents, ignoring case. `DocumentNameResolver` can override an endpoint's document when it returns a registered name; otherwise a recognized `ApiDescription.GroupName` wins, then Monica-owned endpoints go to the Monica document, then role-owned operations go to their role document, and remaining endpoints go to the business document. Unknown resolver names fall through with a diagnostic. Framework endpoints use the business document when the separate Monica document is disabled.

Direct registration requires the host's API Explorer services. Normal MVC/WebApi composition supplies controller discovery; register `builder.Services.AddEndpointsApiExplorer()` for Minimal API metadata, including in mixed hosts.

```csharp
monica.AddSwagger(options =>
{
    options.ApiVersion = "v1";
    options.BusinessDocumentTitle = "Ordering API";
});
```

`DocumentAssemblies` selects runtime XML documentation sources. Enable XML documentation output in those projects. Monica merges the files once per host, resolving explicit `<inheritdoc cref="..."/>` references unless `DisableInheritDocFilter` is set. `DisableXmlDocumentation` skips automatic XML loading.

Enum descriptions prefer `DescriptionAttribute`, then the XML field summary, then the member name. Each registration reuses resolved enum metadata and gives each schema its own JSON nodes. If you call `AddEnumDocumentation` directly, set `XmlNavigators` in its configuration callback. Registration captures the first nonblank summary for each field in source order.

`UseAuth` adds JWT bearer security information to generated OpenAPI documents. It does not grant or restrict access to the workbench or JSON endpoint. If an endpoint exists but is missing from Swagger, inspect type discovery, its `ApiDescription` group, `DocumentNameResolver`, and the selected document before adding another controller.

`ExtendOpenApiAction` receives a `SwaggerOpenApiGenerationBuilder`. Use `ConfigureOptions(Action<OpenApiOptions>)` to register first-party document, operation, or schema transformers for every document. Monica intersects the builder's `DocInclusionPredicate` with Monica-owned document routing: host filters can narrow operations but cannot mix role ownership. Documents registered with `AddDocument(name, info, configure)` are host-owned and are not subject to Monica's routing. Use `AdditionalDocuments` plus `DocumentNameResolver` or recognized groups when a new document should participate in Monica routing instead.

Inject `Monica.WebApi.Swagger.Abstractions.ISwaggerDocumentProvider` for programmatic generation: `DocumentNames` lists the names and `GetDocumentAsync(name, cancellationToken)` resolves them case-insensitively. Request-specific server URLs are available through the HTTP JSON endpoint.

Generation uses the same frozen JSON contract that `ModuleJsonSerialization` applies to MVC and HTTP options. .NET 10's `JsonSchemaExporter` rejects `ReferenceHandler.Preserve`; do not enable reference-preserving serialization in hosts publishing OpenAPI. Component keys are namespace-qualified (nested type separators become dots); closed generic IDs are normalized to characters in `[A-Za-z0-9._-]`. Primitives, arrays and collections follow the first-party inline policy. Collisions fail with the affected CLR types.

Default values in schema metadata must be CLR-typed: for a `DateTime` or nullable `DateTime` property, use `[DefaultValue(typeof(DateTime), "2025-01-01")]` rather than a string-valued default. The generator serializes the value with the property's JSON contract; a mismatched CLR value can fail document generation.

Raw documents use the fixed route `/swagger/{documentName}/swagger.json`. Set `ModuleSwaggerOption.AuthorizationPolicy` to a named host policy when a headless host needs protected documents. Every registered `ISwaggerEndpointAccessAuthorizer` must also allow the HTTP principal; missing configured policies or failed authorization return HTTP 401 or 403 without requiring a challenge scheme. `AddSwaggerUI()` contributes an authorizer that shares the Shell operational page policy. For the controlled Blazor workbench and its static asset prerequisites, use $monica-infra-devops (`references/swagger-ui.md`).

Monica modules can expose optional Minimal API diagnostic routes. The host's `ConfigureModuleSystem(options => options.EnableMinimalApiByDefault = true)` enables them by default, while a module deriving from `MinimalApiModuleOptions<T>` can override that decision; the host default is `false`. Absence of a diagnostic route does not mean its service is absent. Health probes use their own endpoint switches. `MonicaEndpointPort` restricts Monica-owned endpoints to one local port and can add a listener by default; deployments that own the binding can disable `AutoAddMonicaHttpListener`. These settings control whether and where a route is reachable, while [access-control.md](access-control.md) controls caller authentication, permission checks, and CORS.

Sources: `src/Web/Monica.WebApi/Modules/ModuleSwagger.cs`, `src/Web/Monica.WebApi/Swagger/Services/Support/SwaggerDocumentCatalog.cs`, `SwaggerOpenApiConfigurator.cs`, `src/Foundation/Monica.Core/MonicaModuleSystemOptions.cs`, `src/Foundation/Monica.Core/Modularity/Abstractions/MinimalApiModuleOptions.cs`, and `src/Foundation/Monica.Core/Modularity/Extensions/MonicaApplicationBuilderExtensions.cs`.

The native-provider scenarios in `tests/Test.Monica.Web/ApplicationInvocation/SwaggerRoleDocumentTests.cs` cover mixed-role controllers, inherited CRUD ownership, explicit overrides, custom predicate exclusions, remote placement, empty selected-role documents, name collisions and standalone defaults.

## CRUD collection responses

With Swagger enabled, CRUD actions appear in API Explorer by default. Use `[ApiExplorerSettings(IgnoreApi = true)]` to hide a controller or action from documentation. A [typed CRUD service](typed-crud.md) describes its page as `Result<Page<object>>` and its stream as a JSON array. Swagger documents the concrete full-row DTO. When the input supports field selection, the item schema uses `anyOf` for the DTO and an object containing the selected properties. The page retains the envelope, paging fields, and configured JSON names. An action `CancellationToken` comes from MVC execution context and is absent from the request schema.

Use `[CrudCollectionResponse(typeof(StockItemExportRow))]` from `Monica.WebApi.Annotations` on a custom `Task<Result<Page<object>>>` or `IAsyncEnumerable<object>` action to document an alternate full-row type. The standard `GetListAsync`, `ListAsync`, and `ListStreamAsync` actions supply their row metadata. Compare this response contract with existing generated clients and refresh clients that need to consume the changed item schemas.
