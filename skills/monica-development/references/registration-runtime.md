# Module registration and runtime contracts

## Declare a module

Follow the [package layout](../../monica-architecture/references/module-layout.md) and `src/Hosting/Monica.StateStore/Modules/ModuleTaskProgress.cs`.

1. Define `Module{Name}Option : ModuleOptions<Module{Name}>` and `Module{Name} : MonicaModule<Module{Name}Option>`. The concrete module type identifies the graph node. `ModuleKey` is diagnostic.
2. In `Monica.Modules` expose `Add{Name}` on `IMonicaBuilder` returning `ModuleRegistration<Module{Name}, Module{Name}Option>` from `builder.AddModule<...>(configure)`. Keep defaults in `ConfigureServices`. For explicit selections use `SatisfyFeature` and, for web-only features, `RequireWebHost`.
3. In a [scenario host](../../monica-unit-testing/references/standards.md#scenario-ownership), verify defaults and resolution in a fresh scope after direct and transitive registration. Missing required selections must fail composition.

### Describe dependencies

| In `Describe(ModuleDescriptor)` | Effect |
| --- | --- |
| `Require<TModule>()` | Include a dependency. `Require<TModule, TOptions>(configure)` also supplies option defaults. |
| `AfterIfPresent<TModule>()`, `BeforeIfPresent<TModule>()` | Order against an active target. Module ordering applies within each middleware stage. |
| `RequireFeature(...)` | Require a selection on this module. For a declared hard dependency use `RequireDependencyFeature<TModule>(...)`. |

On a fluent registration, `Require<TModule, TOptions>(dependency => dependency.Configure(configure))` takes a synchronous **registration** callback. `Include<TModule, TOptions>(provider => provider.Configure(configure))` selects a companion without a graph edge. Both return the original registration. The provider can require its parent in `Describe`.

Options finalize dependency-first before service callbacks. Dependency defaults precede host contributions in declaration order. Named profiles keep declaration order across both groups. Read `Option` locally, `GetOptions<TModule, TOptions>()` for direct dependencies and `TryGetOptions<TModule, TOptions>()` for direct optional ordering.

Keep constructors and `Describe` independent of `Option`, `Application`, `Logger`, `ModuleKey` and host-backed helpers (`MO2001`). The analyzer skips nested functions and does not follow calls. Read state after binding. Lifecycle overrides, application composition and startup work must be synchronous (`MO2002`).

Hosts place native middleware through `app.UseMonica(pipeline => ...)`. Modules choose a `ModuleWebStage`. `BeforeRouting` precedes the host's pre-routing callbacks. `AfterRoutingAdmission` handles early application admission. `Authentication` and `Authorization` surround host identity enrichment. The host callback `pipeline.AfterRouting` runs between admission and authentication. Use `ModuleWebStage.AfterAuthorization` for ordinary module middleware after authorization. Choose the stage for the module's responsibility before declaring any within-stage ordering.

## Compose application registrations

One `IApplicationCompositionModule` owns application composition. After the user callback and initial dependency descriptions, Core finalizes its options once.

1. `PrepareApplication` compiles the model and may project the deployment name via `MonicaApplication.ProjectApplicationIdentity`. It cannot read other modules' options or resolve services.
2. Core freezes identity and discovery. `RegisterApplication` declares services and modules before the builder closes. Core describes new dependencies before sealing the graph. A second authority, a change to the prepared authority or recursive registration fails composition.

`Composition.RunRegistration(declarationType, callback)` captures `Composition.RegistrationOwner`. Option and profile callbacks, service and Web contributions, startup work, serial commits and finalizers restore that owner. During option and profile callbacks `CurrentContributorModuleType` identifies the immediate contributor, or null for host contributions. Read the origin from `ModuleCompositionContext.RegistrationOwner`. Shared modules have unowned lifecycles, so retain ownership per declaration. Core records descriptor ownership without invoking factories, including hosted services added during finalization. Passive services remain available.

Module callbacks run serially. Use `ScheduleStartupWork(name, work, commit, barrier)` for independent synchronous computation. Keep registration changes in the optional serial commit. Choose a remaining boundary before the first reader.

| Submit from | Earliest barrier |
| --- | --- |
| `ConfigureBuilder` or `ConfigureServices` | `BeforeTypeDiscovery` (before discovery commits, after query evaluation) |
| Discovery commit | `BeforePostConfigureServices` |
| `PostConfigureServices` | `BeforeServiceRegistrationCompletion` (default) |

For example, `ModuleConfiguration` analyzes matched types while discovery continues and publishes definitions before post-configuration. A worker failure skips that boundary’s commits. Successful batches commit in module and submission order. All workers finish before `AddMonica` returns or throws. Use Generic Host lifecycle hooks for asynchronous work or initialization requiring DI.

## Coordinate state and service finalization

Share runtime state through a module-owned singleton or internal registry. Avoid mutable options and builder closures. Keep mandatory services, middleware, endpoints and post-configuration in the module so transitive registration works.

Framework extensions that must share state before DI use `IMonicaCompositionContext.Composition`, the same `MonicaCompositionState` exposed by the builder, module composition context and `MonicaApplication`. `GetOrAdd<TState>` creates one host-owned state per type; recursive creation fails, and new state cannot be added after finalization. The extension owns any disposable resources it creates. `StartupConfiguration` is an immutable, shape-aware source snapshot captured before the user callback; `LiveConfiguration` retains accepted reloads and later projections. Never construct a temporary service provider or flatten the snapshot through `AsEnumerable()` to implement an early typed reader.

`Composition.OnServicesFinalized(complete, validate)` registers framework completion and an optional final invariant check after all module service phases and the `BeforeServiceRegistrationCompletion` barrier, before service-contract validation. All completion callbacks run first and may install final adapters; then every validation callback receives the same read-only descriptor snapshot. Neither pass may resolve services, add modules or register more hooks. Validators must not mutate registrations. The callbacks run once. This validates composition through the return of `AddMonica`; arbitrary later changes to the raw service collection are outside that boundary. Configuration installs frozen accessors during completion and rejects conflicting options contributions during validation, including contributions from later completion callbacks.

The configuration owner installs `Composition.ValidateEnvironmentFiles` once its definition inventory is complete. It validates each selected file independently, including lower-priority values hidden by another provider, before a candidate replaces the last accepted values and shapes. Use `ConfigurationSourcePathException` for a controlled path-only rejection; other callback exception messages are withheld from reload diagnostics. This callback must not bind runtime services or write a shared store.

## Discover types and inspect the graph

Configure host assembly scope once with `monica.ConfigureTypeDiscovery(options => options.Add(...).Exclude(...))`; `ExcludeDefault()` is appropriate only when the host supplies the complete scope. A module declares structural `TypeQuery` matches through one `DeclareTypeDiscovery(TypeDiscoveryPlan<TOptions>)` override. Monica analyzes all non-empty plans over one type universe, then commits in graph and declaration order after ordinary registration and before `PostConfigureServices`. A non-empty query still commits with zero matches. Use the commit context's indexed `Registrations` writer for high-volume registrations; do not retain temporary reflection matches unless runtime behavior owns them.

When a discovered contract definition is closed by another discovered type, `BusinessTypeShape.MakeGenericType(typeArguments)` returns a cached closed structural shape owned by that definition. It rejects arguments that remain open. This does not expand any module's discovery matches: the consuming module owns the derived relationship and must retain the original discovery scope, including exclusions. Factory-only infrastructure helpers should declare `[ExcludeFromBusinessTypeDiscovery]` when they must not participate in any module's business queries.

If a module uses `IStringLocalizer<TResource>`, declare `ModuleLocalization` as an intrinsic dependency in `Describe(...)` and contribute the resource marker there. Keep marker classes and JSON under project-root `Localization/`. Inject localizers into DI-created types; static helpers receive a localizer argument or delegate formatting to an injected formatter. Use `ILocalizationCatalog` for genuinely generic lookup. Do not introduce ambient localization state.

`ModuleDiagnosticsFacade.GetSnapshotAsync()` gives a cached immutable composition view per revision. Load assembly inventory and option details only when needed. `CreateExportAsync()` omits option values, assembly paths, stack traces, and raw exceptions. Mark secret options with `[ModuleOptionDiagnosticsSensitive]` or `ConfigureModuleOptionDiagnostics(...MarkSensitive(...))`. `RevealSensitive` is a Development-only, uncached bounded-scalar view and never changes the sanitized export. Startup budgets report measured thresholds only when configured.

Declare permissions through `Require<ModuleAuthorization, ModuleAuthorizationOption>` in the runtime module. Set the UI component's declared, resource-independent grants in `PageRegistration.RequiredPermissions`. Every listed grant applies to each route alias and navigation entry. Every unmatched permission is denied, including in Development. See `$monica-infra-ui` → `references/shell-and-access.md#operational-page-access-and-error-boundaries` for page admission and `$monica-infra-web` → `references/access-control.md` for endpoint and facade ownership. Application debug mode controls diagnostic disclosure independently.

Inspect the composed host through `MonicaApplication.Modules` and `MonicaApplication.Dependencies`. Use `Modules.RuntimeSnapshots` for module type, order and phase. For provider discovery, call `Modules.GetModuleProviders(typeof(ModuleStateStore))` and match each snapshot's `Provider` against the family contract, such as `IStateStoreModuleProvider`. Read named profile presence with `HasOptionProfile`. Keep module construction and lifecycle calls inside the host.

## Expose a module management API

Implement `IManagementApiModule` with ordinary `ModuleOptions<TModule>`. Only `UseManagementApi()` from `Monica.Modules` selects the routes and requires a web host. The first selection owns the group, including role admission. Repeated selections map once.

```csharp
// Inside a module that declares Warehouse.View through ModuleAuthorization.
public void MapManagementApi(IEndpointRouteBuilder endpoints) =>
    endpoints.MapGet("/warehouse/status", async (WarehouseFacade facade) =>
        (await facade.GetStatusAsync()).GetResponse())
        .RequirePermission("Warehouse.View");
```

Inside `builder.AddMonica(...)`, call `monica.AddWarehouse().UseManagementApi()`. Grant access separately. See `ManagementApiRegistrationTests` for a complete host.

Map HTTP features that have their own registration contract through `UseEndpoints(context, ...)` in `ConfigureEndpoints`. Both paths supply module ownership and the operational access marker. Chain `.RequirePermission(...)` to each route or its group, or use `.AuthorizeInFacade(...)` for a resource check enforced inside the scoped facade. Document any deliberately public route with `.AllowAnonymous()`. A separately mapped operational export needs `.WithMetadata(new OperationalAccessContract())` as well as its explicit contract. Map probes, application hubs and shell infrastructure separately with their appropriate endpoint kinds.
