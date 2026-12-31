# Inspect the Building Blocks catalog

Grant `BuildingBlocks.View` for the catalog pages, enum references, scoped `BuildingBlocksFacade` and the optional HTTP enum query. This read permission allows inspecting discovery results. Invoking a published operation still requires its own application authorization.

Register `monica.AddBuildingBlocks()` inside `builder.AddMonica(...)` and include the application's assemblies in type discovery. Event and handler inspection works without a bus transport. `AddBuildingBlocksUI()` (package `Monica.BuildingBlocks.UI`) composes Building Blocks, localization and Console pages. With `AddUIShell()`, Overview, Catalog, Graph and Enum Reference appear together under Platform. Each route has its own registered component and requires the same read grant. The UI reads the facade directly. Select `monica.AddBuildingBlocks().UseManagementApi()` to publish `GET /framework/enum`. The optional `name` parameter filters by short enum name. Omitting it returns all discovered enum metadata.

| Question | Where to look |
| --- | --- |
| Which units lack context or need attention? | `/building-blocks` shows catalog coverage. An empty catalog has no coverage percentage. |
| Which domain API, handler or resource was discovered? | `/building-blocks/catalog` opens the type by full CLR identity and shows its methods. |
| What depends on a unit? | `/building-blocks/graph` shows edges from consumer to dependency. The accessible ledger follows the visible graph. Isolating a connected component follows both directions. |
| What do enum positions mean in this host? | `/building-blocks/enums` displays each named member at its zero-based CLR declaration position, including aliases. |

`Monica.BuildingBlocks` references `Monica.DataChannel`. The catalog recognizes implementations of `IDataChannelSetup` without constructing them or activating channels. To register a setup with the host, call `monica.AddDataChannel().UseSetup<TSetup>()`.

For a job missing from the expected category, check the execution contract. The catalog recognizes `IJob` with `JobConfig.CronSchedule` as recurring. A parameterless `IJob` without a schedule and a typed `IJob<TArgs>` are triggered jobs. Only the typed form has a payload type. See `$monica-infra-jobs` → `references/scheduler.md#declare-recurring-and-triggered-jobs`.

Use `/building-blocks/catalog?runtime=assigned` for local and shared placement, including unobserved units. `runtime=working` requires `IsWorkingInCurrentHost`. Inspect the unit's own runtime evidence separately from role coverage. A failed worker can coexist with a callable handler on the same active owner. Follow the role links to inspect deployment or compiled dependencies when the relevant discovery pages are authorized.

## Read and share enum reference entries

`BuildingBlocksFacade.GetEnumReferenceAsync()` reads public enums from the host's discovered business assemblies. The page retains its last successful capture if refresh fails. Search requires all terms to match one entry in the assembly, enum, or member pane. Share a selection through `q`, `assembly`, `enum`, and `member`. For colliding short names, the page links using full identities. Copy commands provide the assembly identity, enum name, member name, or member list in declaration order.

Apply `DescriptionAttribute` for invariant text, or `EnumMemberDescriptionAttribute(cultureName, description)` from `Monica.BuildingBlocks.Annotations` for each translation. The page checks the active culture and its parents before using invariant text. For English, an invariant description containing Han characters is reported as missing a translation and remains visible in Chinese. Search includes the declared translations. The catalog reads attribute metadata without running constructors.

## Interpret discovery and naming

Runtime and source catalogs identify `ApplicationContract` interfaces, `CommandHandler`, `QueryHandler` and `ResourceService` implementations. Shared input and output records describe data. The compiled application model records operation identity, role, exposure, and transport bindings by method. Enable `ModuleBuildingBlocksOption.Naming.Enabled` to collect naming diagnostics in the configured discovery scope.

The catalog recognizes domain services by inheritance from `DomainService`. The default naming rule expects `DomainService{Purpose}`, for example `DomainServiceOrderPricing`. Warning mode keeps the service in the catalog and reports a naming alert. Strict mode rejects violations during composition.

The catalog reads `[Configuration]` from the class and records each distinct pair of consumer and constructor accessor (`IOptions<T>`, `IOptionsSnapshot<T>` or `IOptionsMonitor<T>`). It works without the Configuration module. The detail shows ownership and the class default. For an online Managed declaration, a consumer using `IOptions<T>` gets an inline reminder to check for cached values. Property overrides and [write impact](../../monica-infra-configuration/references/runtime-changes.md#review-write-impact) belong to Configuration. Enabling or removing the catalog leaves both unchanged.

Check assembly inventory when a contract or implementation is missing. Add method-level requirement attributes for requirements specific to a single operation. Use type metadata to describe the contract or implementation group. See `$monica-application-building-blocks` → `references/model/metadata-and-requirements.md`.

Both catalogs recognize repositories through `IRepository<TEntity>`, including inherited implementations. A domain interface can have a different name or be omitted. The catalog links the implementation to its entity. Naming rules apply to the implementation after classification.

`IDomainEvent` identifies a domain fact. `IEventHandler<T>` and `IBatchEventHandler<T>` both appear as `EventHandler`. The host selects the transport independently. Keep the generic event definition in scope when handlers use closed payload types.

`BuildingBlocksFacade.GetDomainEventsAsync()` returns full CLR identities and sample payloads. A short name can be ambiguous (`IBuildingBlockCatalog.FindByName` returns null). Constructor-bound payloads can lack a sample and recursive references appear as null. Catalog discovery alone does not verify delivery. Use the EventBus subscription test (`$monica-infra-messaging` → `references/event-bus.md#manual-delivery-and-held-subscriptions`) for that.

## Interpret role and routing evidence

Refresh reads the startup catalog and current instance's role health. It does not rescan assemblies. Failed refreshes retain the last successful snapshot with its capture time. With a compiled application model, the graph can show declared domains, roles and local placement. On an instance where a role is inactive, the peer's health is unknown. Without the model, the catalog can still show host and shared assemblies and static relationships.

For a modeled contract or implementation, `BuildingBlockSummary.Exposure` is populated when its methods share one exposure. Inspect each method for role, intent, operation ID and exposure. `Internal` and `PublicHttp` flags can coexist. Check the selected `InternalRpcBinding` or `PublicHttpBinding` for the route and parameter sources. Local-only methods have no HTTP binding.

Routing badges reflect compiled contract dependencies, role placement and local implementation availability. Use HTTP and execution telemetry to inspect an observed call, including product authority overrides. Include the contract assembly to retain evidence for operations implemented by a peer.

Tag clusters use the first declared tag by default. Set `ModuleBuildingBlocksOption.PrimaryTagSelector` to choose another declared tag. To share a specific inspection, use the page URL. `inspect` carries the exact CLR identity, `tab` selects the evidence, and `focus` identifies a graph trace subject. Clearing all kinds (`kinds=none`) produces an empty selection. Omitting `kinds` includes all kinds.

The graph's six modes share one Canvas viewport and accessible ledger. Scope filters and trace depth change the visible population; selection, grouping, density and edge presentation operate on that population. Selecting a node inside a collapsed fallback group expands it. The force sliders apply on release, and force layout runs asynchronously. Export SVG captures the current viewport and zoom with the chosen fields, focus and collapsed groups, retaining full vector detail even when zoomed out rather than exporting an unbounded full catalog.
