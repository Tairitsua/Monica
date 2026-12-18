# API documentation and endpoint visibility

`AddSwagger()` may be registered directly; `AddWebApi()` already requires it. It uses the first-party `Microsoft.AspNetCore.OpenApi` generator with OpenAPI 3.0 and exposes headless JSON documents. The primary business document defaults to `v1`; a separate Monica framework document is enabled by default. With `AddApplicationModel()`, it also registers `role.<roleId>` for each selected, locally available role, titled with that role ID. Empty role documents remain available so the selector reflects the host's explicit topology. Hosts without an application model retain the business/framework defaults.

Mapped operations use their logical role ownership and their HTTP binding's identifier as the OpenAPI operation ID. Each public operation contributes one method and path. Route keys come from individual parameters. JSON schemas retain all declared body fields, including names also used in the route. The framework and business documents can also include ordinary Minimal API handlers. Role documents describe active local implementations.

Internal operations and operations owned by inactive roles are excluded from API Explorer. Public operations may still use DTOs shared with internal operations. Configure [transport admission](endpoints-and-execution.md#role-owned-endpoint-admission) for internal receivers.

SignalR Swagger scans Monica's native SignalR annotations to generate synthetic method descriptions separately from HTTP API Explorer. Monica routes concrete hubs using `HubMetadata.HubType`, so inherited methods retain their concrete hub's role and disabled roles contribute no hub operations or schemas. Public hub document selectors and native overrides remain available; global candidate document selection intersects native ownership. Annotated interfaces and non-hub descriptions use candidate selection outside concrete-hub role routing. See SignalR Swagger descriptions (`$monica-infra-messaging` → `references/signalr.md#swagger-descriptions`) for selection and scan constraints.

`AdditionalDocuments` adds more named documents. Names must be unique across configured, role and extension-added documents, ignoring case. `DocumentNameResolver` can override an endpoint's document when it returns a registered name; otherwise a recognized `ApiDescription.GroupName` wins, then Monica-owned endpoints go to the Monica document, then role-owned operations go to their role document, and remaining endpoints go to the business document. Unknown resolver names fall through with a diagnostic. Framework endpoints use the business document when the separate Monica document is disabled.

The Swagger module registers endpoint API Explorer for Minimal API discovery.

```csharp
monica.AddSwagger(options =>
{
    options.ApiVersion = "v1";
    options.BusinessDocumentTitle = "Ordering API";
});
```

`DocumentAssemblies` selects runtime XML documentation sources. Enable XML documentation output in those projects. Monica merges the files once per host. Operation text uses the implementation method and falls back to its contract declaration. Monica resolves explicit `<inheritdoc cref="..."/>` references unless `DisableInheritDocFilter` is set. `DisableXmlDocumentation` skips automatic XML loading.

Enum descriptions prefer `DescriptionAttribute`, then the XML field summary, then the member name. Each registration reuses resolved enum metadata and gives each schema its own JSON nodes. If you call `AddEnumDocumentation` directly, set `XmlNavigators` in its configuration callback. Registration captures the first nonblank summary for each field in source order.

`UseAuth` adds JWT bearer security information to generated OpenAPI documents. It does not grant or restrict access to the workbench or JSON endpoint. If an endpoint exists but is missing from Swagger, inspect type discovery, its `ApiDescription` group, `DocumentNameResolver`, and the selected document.

`ExtendOpenApiAction` receives a `SwaggerOpenApiGenerationBuilder`. Use `ConfigureOptions(Action<OpenApiOptions>)` to register first-party document, operation, or schema transformers for every document. Monica intersects the builder's `DocInclusionPredicate` with Monica-owned document routing: host filters can narrow operations but cannot mix role ownership. Documents registered with `AddDocument(name, info, configure)` are host-owned and are not subject to Monica's routing. Use `AdditionalDocuments` plus `DocumentNameResolver` or recognized groups when a new document should participate in Monica routing instead.

Inject `Monica.WebApi.Swagger.Abstractions.ISwaggerDocumentProvider` for programmatic generation: `DocumentNames` lists the names and `GetDocumentAsync(name, cancellationToken)` resolves them case-insensitively. Request-specific server URLs are available through the HTTP JSON endpoint.

Generation uses the frozen HTTP JSON contract from `ModuleJsonSerialization`. .NET 10's `JsonSchemaExporter` rejects `ReferenceHandler.Preserve`; do not enable reference-preserving serialization in hosts publishing OpenAPI. Component keys are namespace-qualified (nested type separators become dots); closed generic IDs are normalized to characters in `[A-Za-z0-9._-]`. Primitives, arrays and collections follow the first-party inline policy. Collisions fail with the affected CLR types.

Default values in schema metadata must be CLR-typed: for a `DateTime` or nullable `DateTime` property, use `[DefaultValue(typeof(DateTime), "2025-01-01")]` rather than a string-valued default. The generator serializes the value with the property's JSON contract; a mismatched CLR value can fail document generation.

Raw documents at `/swagger/{documentName}/swagger.json` and the optional Blazor workbench require `Swagger.View`. Configure `monica.AddAuthorization(a => a.For(SwaggerPermissions.View).RequireAuthenticated())` and the host authentication scheme. An unconfigured permission denies document access in every environment. See [access control](access-control.md) and the $monica-infra-devops (`references/swagger-ui.md`).

Management routes are opt-in for each module. Inside `builder.AddMonica(...)`, select only the groups the host needs with `monica.AddBuildingBlocks().UseManagementApi()`, `monica.AddDataChannel().UseManagementApi()` or `monica.AddServiceDiscovery().AsStandalone().UseMemoryStorage().UseManagementApi()`. Each group is read-only. The corresponding workbench calls its facade without selecting the HTTP group. [Access control](access-control.md) governs the individual permissions.

Model metadata, Prometheus scraping, Git webhooks and Markdown image serving follow their feature registrations. Health probes use their own endpoint switches. `MonicaEndpointPort` checks the local connection port for marked routes, including management groups, Swagger documents, UI resources and health probes. Other listeners return 404 for these routes. Application operations retain their own admission rules and may still match on that port. Disable `AutoAddMonicaHttpListener` when the deployment owns listener binding.

Sources: `src/Web/Monica.WebApi/Modules/ModuleSwagger.cs`, `src/Web/Monica.WebApi/Swagger/Services/Support/SwaggerDocumentCatalog.cs`, `SwaggerOpenApiConfigurator.cs`, `src/Foundation/Monica.Core/MonicaModuleSystemOptions.cs`, `src/Foundation/Monica.Core/Modularity/Extensions/ManagementApiRegistrationExtensions.cs`, and `src/Foundation/Monica.Core/Modularity/Extensions/MonicaApplicationBuilderExtensions.cs`.

The native-provider scenarios in `tests/Test.Monica.Web/ApplicationInvocation/SwaggerRoleDocumentTests.cs` cover operation role ownership, explicit document overrides, custom predicate exclusions, remote placement, empty role documents, name collisions, and standalone defaults.

## Collection responses

Use `[CollectionResponse(typeof(StockItemRow))]` from `Monica.ApplicationModel.Annotations` on a projected HTTP method to describe its full-row DTO. A page keeps the configured result and paging fields. A stream documents a bare JSON array. When a page or stream input implements `IFieldSelectionRequest`, the item schema accepts both the full DTO and a selected-field object.

Downloads document a binary success body and the standard JSON failure envelope. Form uploads document native file fields as multipart binary values. The request schema omits cancellation and JSON fields supplied by route placeholders. See [resource operations](resource-operations.md) for composing the underlying reads.
