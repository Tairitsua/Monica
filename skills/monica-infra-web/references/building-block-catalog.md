# Inspect the Building Blocks catalog

Grant `BuildingBlocks.View` for the catalog pages, enum references, scoped `BuildingBlocksFacade` and enabled catalog endpoints. This read permission allows inspecting discovery results. Invoking a published operation still requires its own application authorization.

Register `monica.AddBuildingBlocks()` inside `builder.AddMonica(...)` and include the application's assemblies in type discovery. Event and handler inspection works without a bus transport. `AddBuildingBlocksUI()` (package `Monica.BuildingBlocks.UI`) composes Building Blocks, localization and Console pages. Add `AddUIShell()` only when the host needs shared navigation. The UI reads the facade directly. Set the module's `EnableMinimalApi` or the host's `EnableMinimalApiByDefault` when exposing the optional `/framework/building-blocks` HTTP routes.

For Serilog enrichment, pass the current host's `IBuildingBlockCatalog` to `WithDynamicSourceContext(catalog)` from `Monica.BuildingBlocks.Providers.Serilog`. The enricher looks up the original `SourceContext` and supplies the metadata title as `BuildingBlockName` unless the event already has one. Use the unchanged category for cross-provider filtering.

| Question | Where to look |
| --- | --- |
| Which units lack context or need attention? | `/building-blocks` shows catalog coverage. An empty catalog has no coverage percentage. |
| Which request, response or handler was discovered? | `/building-blocks/catalog` opens the unit by full CLR identity. A request handler's `ResponseType` is its complete declared response, including an adopted custom envelope. |
| What depends on a unit? | `/building-blocks/graph` shows edges from consumer to dependency. The accessible ledger follows the visible graph. Isolating a connected component follows both directions. |
| What do enum positions mean in this host? | `/enum-reference` displays each named member at its zero-based CLR declaration position, including aliases. |

## Read and share enum reference entries

`BuildingBlocksFacade.GetEnumReferenceAsync()` reads public enums from the host's discovered business assemblies. The page retains its last successful capture if refresh fails. Search requires all terms to match one entry in the assembly, enum, or member pane. Share a selection through `q`, `assembly`, `enum`, and `member`. For colliding short names, the page links using full identities. Copy commands provide the assembly identity, enum name, member name, or member list in declaration order.

Apply `DescriptionAttribute` for invariant text, or `EnumMemberDescriptionAttribute(cultureName, description)` from `Monica.BuildingBlocks.Annotations` for each translation. The page checks the active culture and its parents before using invariant text. For English, an invariant description containing Han characters is reported as missing a translation and remains visible in Chinese. Search includes the declared translations. The catalog reads attribute metadata without running constructors.

## Interpret discovery and naming

Runtime and source catalogs recognize the native `ApplicationRequestHandler<TRequest, TResponse>` family and its concrete specializations. Requests implementing `IRequest<TResponse>` or `IResultRequestBase` participate in discovery. CRUD services are classified through `ICrudApplicationService`. `AddBuildingBlocks()` does not activate CRUD, MVC or repositories. Naming uses the configured service prefix when `AddWebApiCrud()` is present. For context declarations and naming conventions, see `$monica-application-building-blocks` (`references/model/metadata-and-requirements.md` and `references/model/naming-and-placement.md`). Enable `ModuleBuildingBlocksOption.Naming.Enabled` to collect naming diagnostics within the configured discovery scope.

Closed generic requests and event payloads referenced by discovered handlers require their generic definitions in scope. Open generic definitions do not appear as catalog units. A missing definition can leave an association warning. Batch event handlers appear as distributed-event handlers associated with their event. For implementing one, see batch consumers (`$monica-infra-messaging` → `references/event-bus.md#explicit-batch-consumers`).

`BuildingBlocksFacade.GetDomainEventsAsync()` and `GET /framework/building-blocks/domain-event` return full CLR identities and sample payloads. A short name can be ambiguous (`IBuildingBlockCatalog.FindByName` returns null). Constructor-bound payloads can lack a sample and recursive references appear as null. Catalog discovery alone does not verify delivery. Use the EventBus subscription test (`$monica-infra-messaging` → `references/event-bus.md#manual-delivery-and-held-subscriptions`) for that.

## Interpret role and routing evidence

Refresh reads the startup catalog and current instance's role health. It does not rescan assemblies. Failed refreshes retain the last successful snapshot with its capture time. With a compiled application model, the graph can show declared domains, roles and local placement. On an instance where a role is inactive, the peer's health is unknown. Without the model, the catalog can still show host and shared assemblies and static relationships.

For modeled requests and handlers, `BuildingBlockSummary.Exposure` describes the declaration: `LocalOnly` (no published contract or receiver), `PublishedInternal` (generated API with reserved transport), `PublishedHttp` (generated API reusing a public endpoint), or `HttpOnly` (public receiver without a published API). A missing value is not evidence of an HTTP endpoint. Calls to either published form contribute dependency edges. The internal MVC controller is transport infrastructure, not a second business operation or public HTTP API.

Routing badges reflect published API dependencies, active placement and local handler availability before authority overrides. They cannot establish whether a network call actually occurred. Include the published request assembly to retain evidence for peer-only handlers. For configuration units, consult the Startup and Managed contracts in `$monica-application-building-blocks` (`references/templates/configuration.md`) when interpreting reload evidence.

Tag clusters use the first declared tag by default. Set `ModuleBuildingBlocksOption.PrimaryTagSelector` to choose another declared tag. To share a specific inspection, use the page URL. `inspect` carries the exact CLR identity, `tab` selects the evidence, and `focus` identifies a graph trace subject. Clearing all kinds (`kinds=none`) produces an empty selection. Omitting `kinds` includes all kinds.

The graph's six modes share one Canvas viewport and accessible ledger. Scope filters and trace depth change the visible population; selection, grouping, density and edge presentation operate on that population. Selecting a node inside a collapsed fallback group expands it. The force sliders apply on release, and force layout runs asynchronously. Export SVG captures the current viewport and zoom with the chosen fields, focus and collapsed groups, retaining full vector detail even when zoomed out rather than exporting an unbounded full catalog.
