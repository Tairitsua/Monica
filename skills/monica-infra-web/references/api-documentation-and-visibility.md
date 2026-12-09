# API documentation and endpoint visibility

`AddSwagger()` may be registered directly; `AddWebApi()` already requires it. It adds Swagger generation and UI to a Web host. The primary business document defaults to `v1`; a separate Monica framework document is enabled by default. With `AddApplicationModel()`, it also registers `role.<roleId>` for each selected, locally available role, titled with that role ID. Empty role documents remain available so the selector reflects the host's explicit topology. Hosts without an application model retain the business/framework defaults. The UI route prefix defaults to `swagger`.

HTTP operations populate documents through mapped API Explorer descriptions. Generated application receiver actions resolve their request through the compiled operation ownership, so a single domain controller can contribute operations to several role documents. Local request endpoints, auto-CRUD and manual controllers use the concrete controller assembly's role; inherited framework or domain methods do not change that owner. Minimal handlers use their actual method assembly when API Explorer supplies it. Documentation never activates a remote role or creates a receiver.

SignalR Swagger scans Monica's native SignalR annotations to generate synthetic method descriptions separately from HTTP API Explorer. Monica routes concrete hubs using `HubMetadata.HubType`, so inherited methods retain their concrete hub's role and disabled roles contribute no hub operations or schemas. Public hub document selectors and native overrides remain available; global candidate document selection intersects native ownership. Annotated interfaces and non-hub descriptions use candidate selection outside concrete-hub role routing. See [SignalR Swagger descriptions](../../monica-infra-messaging/references/signalr.md#swagger-descriptions) for selection and scan constraints.

`AdditionalDocuments` adds more named documents. Names must be unique across configured, role and extension-added documents, ignoring case. `DocumentNameResolver` can override an endpoint's document when it returns a registered name; otherwise a recognized `ApiDescription.GroupName` wins, then Monica-owned endpoints go to the Monica document, then role-owned operations go to their role document, and remaining endpoints go to the business document. Unknown resolver names fall through with a diagnostic. Framework endpoints use the business document when the separate Monica document is disabled.

Direct registration requires the host's API Explorer services. Normal MVC/WebApi composition supplies controller discovery; register `builder.Services.AddEndpointsApiExplorer()` for Minimal API metadata, including in mixed hosts.

```csharp
monica.AddSwagger(options =>
{
    options.ApiVersion = "v1";
    options.BusinessDocumentTitle = "Ordering API";
});
```

`DocumentAssemblies` selects XML documentation sources when enabled; those projects need XML documentation output. `UseAuth` adds JWT bearer security information to generated OpenAPI documents. It does not by itself place an authorization policy on the Swagger UI route: set Web access policy separately when the UI must be restricted. If an endpoint exists but is missing from Swagger, inspect type discovery, its `ApiDescription` group, `DocumentNameResolver`, and the selected document before adding another controller.

`ExtendSwaggerGenAction` still owns generation customization. When it replaces `DocInclusionPredicate`, Monica combines that predicate with native document routing: host filters can exclude operations, but a broad predicate cannot copy every role's operations into every native document. A document registered directly through the extension's `SwaggerDoc(...)` remains host-owned and uses that custom predicate. Use `AdditionalDocuments` plus `DocumentNameResolver` or recognized groups when a new document should participate in Monica routing instead.

The UI prefix changes the HTML location while generated documents remain in the `swagger/{documentName}/swagger.json` namespace. Monica's default document destinations resolve relative to the final UI location, including an empty or nested prefix and the current PathBase. The host's UI extension can replace those destinations and retains ownership of any changed or external URL. For shared themes, saved appearance and application toolbar links, register the separate Swagger workbench in `$monica-infra-devops` (`references/swagger-ui.md`); it preserves native generation and request execution.

If the index opens but the operation list stays blank, verify the native Swagger JavaScript bundle under the active UI prefix and the selected document JSON. The optional Monica workbench then loads its own theme assets from the referenced Razor libraries.

Swagger-specific extension modules can register singleton `Monica.WebApi.Swagger.Abstractions.ISwaggerUIOptionsEnhancer` implementations. Swagger invokes `Apply` during middleware composition after the host's `ExtendSwaggerUIAction` and default URL resolution, in registration order. Keep request-specific work inside the resulting request factory; do not capture scoped circuit state or mutate shared options per request. An index decorator must preserve the host's final factory and native initializer and retain explicit ownership of every produced stream. Ordinary hosts continue to configure `ExtendSwaggerUIAction`; registering an enhancer is a module-extension contract.

Set routing and document overrides in `ExtendSwaggerUIAction`. An enhancer that changes the prefix afterward must also own matching document URLs; automatic URL resolution is not repeated after enhancement.

Monica modules can expose optional Minimal API diagnostic routes. The host's `ConfigureModuleSystem(options => options.EnableMinimalApiByDefault = true)` enables them by default, while a module deriving from `MinimalApiModuleOptions<T>` can override that decision; the host default is `false`. Absence of a diagnostic route does not mean its service is absent. Health probes use their own endpoint switches. `MonicaEndpointPort` restricts Monica-owned endpoints to one local port and can add a listener by default; deployments that own the binding can disable `AutoAddMonicaHttpListener`. These settings control whether and where a route is reachable, while [access-control.md](access-control.md) controls caller authentication, permission checks, and CORS.

Sources: `src/Web/Monica.WebApi/Modules/ModuleSwagger.cs`, `src/Web/Monica.WebApi/Swagger/Services/Support/SwaggerDocumentCatalog.cs`, `SwaggerGenOptionConfigurator.cs`, `src/Foundation/Monica.Core/MonicaModuleSystemOptions.cs`, `src/Foundation/Monica.Core/Modularity/Abstractions/MinimalApiModuleOptions.cs`, and `src/Foundation/Monica.Core/Modularity/Extensions/MonicaApplicationBuilderExtensions.cs`.

The native-provider scenarios in `tests/Test.Monica.Web/ApplicationInvocation/SwaggerRoleDocumentTests.cs` cover mixed-role controllers, inherited CRUD ownership, explicit overrides, custom predicate exclusions, remote placement, empty selected-role documents, name collisions and standalone defaults.

## CRUD collection responses

With Swagger enabled, CRUD actions appear in API Explorer by default. Use `[ApiExplorerSettings(IgnoreApi = true)]` to hide a controller or action from documentation. A [typed CRUD service](typed-crud.md) describes its page as `Result<Page<object>>` and its stream as a JSON array. Swagger documents the concrete full-row DTO. When the input supports field selection, the item schema uses `anyOf` for the DTO and an object containing the selected properties. The page retains the envelope, paging fields, and configured JSON names. An action `CancellationToken` comes from MVC execution context and is absent from the request schema.

Use `[CrudCollectionResponse(typeof(StockItemExportRow))]` from `Monica.WebApi.Annotations` on a custom `Task<Result<Page<object>>>` or `IAsyncEnumerable<object>` action to document an alternate full-row type. The standard `GetListAsync`, `ListAsync`, and `ListStreamAsync` actions supply their row metadata. Compare this response contract with existing generated clients and refresh clients that need to consume the changed item schemas.
