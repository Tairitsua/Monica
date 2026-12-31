# Compose a Monica host

## Start with the host boundary

Call `AddMonica` once before `Build()`. Select capabilities in its synchronous callback. This web host selects module diagnostics.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
{
    monica.AddModuleSystem();
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

On a web host, call `UseMonica()` for middleware and routing, then `MapMonica()` for endpoints, once each before starting. On a generic host created with `Host.CreateApplicationBuilder`, build and start without either call. Selecting a web-only module or feature there fails composition. Pass a `MonicaStartup` marker to `AddMonica` to measure startup through `ApplicationStarted`.

Monica runs domain and role registrations after your callback, then seals and validates the graph before `AddMonica` returns. Modules bring their own dependencies. Choose [service registration and inspection](dependency-injection.md) or [worker observation](hosted-services.md) separately when needed.

Register each host's application permissions and `IAuthorizationHandler` implementations in its composition root. Local calls and HTTP receivers need the same grant rules. Keep any permission encoding and service-account catalog in the application. See `$monica-infra-web` → `references/application-authorization.md`.

## Place native middleware

Keep native service registrations on `builder.Services`. Use `app.UseMonica()` as usual unless middleware needs a position inside Monica. In that case replace that call with a single configuration callback. For example, with host-owned audit and identity middleware and a [native CORS policy](../../monica-infra-web/references/access-control.md#configure-jwt-and-cors-independently):

```csharp
app.UseMonica(pipeline =>
{
    pipeline.BeforeRouting(http => http.UseMiddleware<RequestAuditMiddleware>());
    pipeline.AfterRouting(http => http.UseCors());
    pipeline.BeforeAuthorization(http => http.UseMiddleware<TenantFromClaimsMiddleware>());
});
app.MapMonica();
```

- `BeforeRouting` runs inside pre-routing modules such as exception handling and before route matching. Wrap the rest of the pipeline here to observe rejected requests.
- `AfterRouting` sees the selected endpoint after port and application admission checks, before Monica authentication. Earlier rejections skip it. Module middleware that needs an authorized request uses `ModuleWebStage.AfterAuthorization`.
- `BeforeAuthorization` runs after Monica authentication and before authorization. Use it for claims enrichment. Both identity-related boundaries run even when the corresponding modules are absent.

Callbacks configure the same application builder once at startup. Each boundary appends calls in registration order. Place outer middleware such as forwarded headers before `UseMonica`. Place middleware that needs an authorized request between `UseMonica` and `MapMonica`. Map native host routes with `app.MapGet` and similar APIs.

## Select startup inputs

Supply configuration sources before `AddMonica`. Monica takes a snapshot before invoking the callback. For provider selection and connections, import `Monica.Configuration.Bootstrap` and read `monica.GetStartupOptions<T>()` for a `[Configuration("Section", Kind = ConfigurationKind.Startup)]` type. It validates immediately and stays fixed until restart. [Mark credentials explicitly](../../monica-infra-configuration/references/options-and-validation.md#declare-options-and-rules) on startup options, including connection strings. See [configuration ownership](../../monica-infra-configuration/references/bootstrap-and-stores.md).

- Set `Application:AppId`, `Deployment:Scope` and `Application:AutonomousWork` in configuration. `ConfigureApplication` can supply missing values. Conflicts fail composition. Standalone hosts can use their code identity and `ProjectName` fallback.
- Use `Deployment:Applications` for role placement and deployment names. Identity, discovery, placement and source selection freeze before domain and role callbacks. Those callbacks may register modules and services.
- `AutonomousWork` defaults to `true`. Setting it to `false` holds autonomous work while preserving passive calls and supported manual operations. Placement still governs receivers. Reserve `[ProcessLocal]` for finite in-memory initialization with read-only inputs. See [activation boundaries](application-model.md#activation-boundaries) and [debug disclosure](debug-mode.md).

Set `Application:EnvironmentFiles` to an ordered list of required private JSON files relative to the content root. With standard .NET sources, priority increases from application JSON to environment-specific JSON, selected files, Development user secrets, environment variables and command-line arguments. Later files override earlier ones. The host environment still controls Development features.

The highest-priority source supplying the list replaces the entire list, even when empty or invalid. Files cannot select further files or supply Managed values. A rejected reload preserves the last accepted contents. Live consumers can see accepted reloads. Changing the file list requires restart. Inspect `MonicaApplication.Composition.EnvironmentFileDiagnostics` for value-free reload evidence.

If a custom pipeline has no identifiable appsettings boundary, call `builder.SetMonicaEnvironmentFileInsertionIndex(index)` from `Monica.Core.Configuration` after adding sources and before `AddMonica`. Files go before the indexed source. Pass the source count to append them. An unresolved boundary fails composition.

## Enable module-owned editors

A module can contribute a Managed definition through `DeclareManagedSettings<T>()`. Supply a Store through `AddConfiguration(plan)` or register your own `IOptionsEditor<T>` and runtime options during composition. Keep the original `OptionsRevision` (definition key and Store version) through review. A custom editor should return `OptionsWriteResult.Impact` for committed paths, leave it null for an unchanged or unsuccessful edit, and report refresh failures separately in `Warnings`. See [typed options editing](../../monica-infra-configuration/references/typed-editing.md).

## Select discovery and HTTP exposure

Register ordinary services on `IServiceCollection`. Discovery includes the executable and its reachable project references by default. Add missing assemblies, such as package implementations, with `monica.ConfigureTypeDiscovery(types => types.Add(typeof(OrderHandler).Assembly))`. Use `ExcludeDefault()` only for a complete custom scope. Include contracts, domain cores and packaged role implementations even for roles placed elsewhere. Local calls can still need them.

On a supporting module registration, chain `UseManagementApi()` to select its optional management routes. Grant the required permissions separately. Unconfigured permissions deny access. Workbench registration alone does not select a management group. Check the [HTTP visibility rules](../../monica-infra-web/references/api-documentation-and-visibility.md) for feature-specific endpoints.

Set `MonicaEndpointPort` through `ConfigureModuleSystem` to restrict marked endpoints to a local port. This adds an HTTP listener by default. Set `AutoAddMonicaHttpListener = false` when the deployment owns the binding. For request summaries and query protection see `$monica-infra-observability` → `references/logging.md`.

Class `Skill<TSelf>` definitions and `[SkillSource]` metadata in `Monica.Core` are inert until a consumer loads `Monica.AI.Skills`. Keep skill types in the discovery scope and register annotated facade types as concrete services. `AddMcp().Publish(...)` selects a host endpoint independently of `AddAISkillSystem()`. See `$monica-infra-ai` for selection, authentication and tool publication.

## Diagnose composition

- Before startup, inspect `ModuleRegistrationException.Failures` for the module ID, inclusion path and missing features. Check the named dependency's provider selection and required host kind.
- `MO2001` flags unbound state in module constructors or `Describe`. `MO2002` flags asynchronous work in synchronous composition callbacks. Move that work to a worker or runtime handler. Async route handlers are valid. Fluent `Require` and `Include` return the original registration. Configure the selected dependency or companion inside its callback. See `$monica-development` → `references/registration-runtime.md`.
- After startup, resolve the scoped `ModuleDiagnosticsFacade`. With `ModuleSystem.View`, use `GetSnapshotAsync()` and `ExplainModuleAsync(module.ModuleKey, cancellationToken)` to trace inclusion, disabling, features and option contributors without reading option values. The module type identifies a registration. Use `ModuleKey.Id` to correlate diagnostics.
- For missing types, check `GetAssemblyInventoryAsync()`. Per-module counts can overlap when modules share a discovery query. For held resources, read `GetResourceActivationsAsync()` separately. This shows current admission decisions without starting work. Check runtime readiness with the owning capability.
- `GetModuleOptionsAsync` shows bounded values with sensitive data redacted. Add sensitivity rules through `ConfigureModuleOptionDiagnostics<TModule,TOptions>`. `RevealSensitive` requires Development. `ModuleOptionProfileSelector.NamedOrDefault` preserves the exact service key, including whitespace, and reports fallback. Strict named selection requires a nonblank profile.

## Module System workbench

Register `monica.AddModuleSystemUI()` from `Monica.Core.UI` for Console pages. Add `monica.AddUIShell()` for shared navigation. Grant either permission independently or both for the complete workbench.

| Grant | Console routes and access |
| --- | --- |
| `ModuleSystem.ViewCatalog` | `/modules/dependencies` and `/permissions`. `GetCatalogAsync()` exposes topology, counts, timings and compiled rule metadata without policy sources, raw messages, option values or exports. |
| `ModuleSystem.View` | `/modules`, `/modules/performance`, `/modules/catalog` and `/modules/discovery`. Allows full snapshots, options, assembly inventory, activations and exports. |

The service permission catalog is a separate Platform destination. Link to it with `WorkbenchRoutes.Permissions` or open `/permissions?search=ModuleSystem` from module diagnostics. Its route always requires `ModuleSystem.ViewCatalog`. A caller with both grants can also search and inspect policy sources, native policy names and resource types.

`GetPermissionsAsync()` requires `ModuleSystem.View`. It shows compiled policies. To check an individual caller use the [permission authorizer](../../monica-infra-web/references/access-control.md).

Filter by `ModuleOrigin` to locate custom modules alongside Framework (`Monica.*` assembly with namespace `Monica.Modules`) and Ecosystem (for example `Acme.Monica.Reports` with namespace `Acme.Monica.Reports.Modules`). Other combinations are Custom. Naming confers no trust or privileges.

Use `/modules/dependencies?view=paths` to trace active `Require` edges from a consumer to a prerequisite. The explorer shows shortest paths first, up to 80 paths and 10 hops. An empty result cannot rule out longer chains. For unexpected registration or disablement, inspect the module with `ModuleSystem.View`. The drawer loads `ExplainModuleAsync` on demand. Its inclusion path can contain `Include`, which introduces companions without imposing initialization order. Catalog access alone exposes neither provenance nor option contributions.

On `/modules/performance?span=<spanId>`, compare registration time with worker execution and barrier wait. Only boundaries with scheduled work appear. A zero wait means the work had completed when registration reached the boundary. Worker execution can overlap serial callbacks, so adding the durations overstates elapsed time. `MaxConcurrentStartupWorkItems` limits workers independently of the registration thread.

Use `/modules/discovery?ws=queries` to check a predicate and all its consumers. A shared query runs once. Counting it once per consumer overstates distinct work.

Refresh reads existing composition and current activation records without rescanning. On `/modules?panel=resources`, Non-automatic groups Manual and Disabled resources. These can be intentional host policy decisions. Choose All for Automatic. Baseline import accepts up to 10 MiB of JSON for timing comparison. Exports omit option values, assembly paths, stack traces and discovery criteria.

## Shared host services

- `AddJsonSerialization()` writes `long` as invariant decimal strings and accepts integer numbers or strings. Send JSON `null` to clear `Guid?`. Valid UUIDs write lowercase D format. Empty strings, numbers and malformed UUIDs fail.
- With `EnableEnumFormatValue`, ordinary enum names (case-insensitive) and numbers take precedence over exact nonempty `[EnumFormatValue("V/F")]` values. Unknown text and out-of-range numbers fail.
- Keep `ConfigureSerializer` naming policies aligned across producers and typed consumers. [Page results](../../monica-infra-execution/references/results.md#pagination-and-aggregation) default to keys such as `totalCount` and `currentPage`.
- `AddClock(options => options.LocalTimeZone = CommonTimeZone.China)` selects deployment wall time for audits and UI timestamps. Import `Monica.Core.Clock`. The default is UTC. This leaves lease and freshness calculations unchanged.
- `AddXmlDocumentation()` registers `IXmlDocumentationService` in process. Deploy XML beside its assembly. Lookups cache misses too. Call `ClearCache()` after replacing or adding a file and `GetCachedDocuments()` to inspect loaded metadata.
