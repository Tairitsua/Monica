# Changelog

All notable changes to Monica are documented in this file.

This project follows semantic versioning for public NuGet packages. Release candidates may still include breaking changes before the stable `1.0.0` release.

## [1.0.0-rc.16] - Unreleased

### Added

- [Embedded Assistant](skills/monica-infra-ai/references/assistant.md) shares scoped chat execution across Product and Console views. Applications can expose typed destinations, report object selection, cite original observations and publish native tools through the application invoker.

- [Replica diagnostics](skills/monica-infra-coordination/references/service-discovery.md#share-runtime-evidence-across-replicas) shares bounded run snapshots through the discovery store. Operators can compare registration, role coverage, actual probe results and bidirectional delivery progress across current and retained runs.
- [Tool publication](skills/monica-infra-ai/references/tool-publication.md) shares typed application operations, JobScheduler and Configuration tools, and class skills between MCP and the built-in assistant. Hosts can compare publication manifests and trace scoped invocations.

- [`dotnet new monica-orders`](src/Tooling/Monica.Templates) creates a three-project HTTP example with generated routes, input validation and an in-memory order store.
- [Execution behaviors](skills/monica-infra-execution/references/execution-pipeline.md) can read the receiving endpoint's `OperationHttpBinding` from `context.Features`. Local calls have no transport feature, including calls made inside an HTTP request.
- The order application includes an internal, permission-checked draft-count query on the Reporting role. [Behavior tests](tests/Test.Monica.Reference.Api/Composition/InternalOperationTests.cs) cover local execution, split placement, caller admission and refusal to cross a shared physical transaction.
- [Scoped job tests](skills/monica-application-unit-testing/references/templates.md#recurring-jobs) can run one recurring attempt through the host execution pipeline with `scope.ExecuteRecurringJobAsync<TJob>(instanceId)`.
- [Task-oriented Skills](skills/monica-application/SKILL.md) and [building block templates](skills/monica-application-building-blocks/references/templates) describe application roles, invocation, testing and hosting. The release exports a checksummed knowledge snapshot for Monica Docs.

### Breaking Changes

- Tool approvals now use `ChatApprovalRequestEvent.ToolName`, `CallId`, redacted `Arguments` and optional `SkillScript` metadata. The single-decision facade entry point and script-specific approval components have been removed. Assistant and Chat share creation, first-message titles, and turn execution in `ChatConversationRunner`.

- Chat now owns `ChatSessionWorkspace` in `Monica.AI.Chat.Services` and its warning types in `Monica.AI.Chat.Models`. Resolve UI state from DI. The default history identity uses `ICallerPrincipalResolver` in place of `BlazorChatUserIdentityAccessor`. Native chat tools require approval by default for writes and unclassified calls, and failed result envelopes now fail tool execution.

- Link to `/files/policy` for the FileOps editor and use `view` for [configuration history](skills/monica-infra-configuration/references/configuration-workbench.md). Remove `policy=edit` and `tab` from old links. A snapshot link with an unavailable ID now reports the problem.
- Read `DomainNames` on discovery registrations and services. Upgrade publishers together so standalone domains remain visible. Use `ServiceDiscoveryFacade.CaptureServicesAsync`, `CaptureDomainsAsync` and `CaptureCurrentInstanceAsync` for merged services, domains and the local host. Disappearance history belongs to the UI circuit. Copy individual registrations with `ServiceDiscoverySnapshot.Copy`.
- Acquire a [standalone EventBus listener lease](skills/monica-infra-messaging/references/event-bus-diagnostics.md) with `EventBusTestService.AcquireStandaloneListenerLeaseAsync`. Subscribe and unsubscribe through that lease. Read the active topic from `lease.Snapshot` and replace `PublishTestMessageAsync` with `PublishStandaloneMessageAsync` to retain the message ID. Replaced workbench components and their unused parameters have been removed.
- Supply the collector's `InstrumentId` for every `InstrumentSnapshot`. The diagnostic Prometheus export no longer emits `instrument_id_source`. For remote exception details, send [scoped exception IDs and a structured catalog](skills/monica-infra-execution/references/exception-diagnostics.md). Inline exception fields and formatted stack strings no longer populate diagnostics.
- Discovery reads now require `HealthCheck.View` for role health and readiness. `ReadinessProbeSnapshot` and `ReadinessProbeEntry` moved to `Monica.Core.ApplicationRoles`. Snapshots include the HTTP status code recorded by the endpoint writer.
- MCP hosting moves out of `Monica.AI` into the optional `Monica.AI.Mcp` package. Its namespace remains `Monica.AI.Mcp`. Shared capability types move from `Monica.AI.AgentCapabilities` to `Monica.AI.Skills.AgentCapabilities`. `AddMcp()` no longer registers AI. Class skills no longer declare `McpServerDefinition` or create one server per skill.

- `Monica.Authority` now supplies optional JWT authentication. Applications own password storage, organization codes, service accounts and permission encoding. The [named grant example](skills/monica-infra-web/references/application-authorization.md) and [indexed permission template](skills/monica-infra-web/references/permission-bit-authorization.md) use the existing authorization kernel.
- [JWT issuance and refresh](skills/monica-infra-web/references/jwt-authentication.md) use `IAccessTokenIssuer.Issue` for access alone or `IJwtAuthManager.Issue` for a pair. `RefreshAsync` requires the same stable `uid`, reloads claims and rotates the refresh token once. `RevokeAll` targets the subject on the current host.

- [Configuration](skills/monica-infra-configuration/references/runtime-changes.md#review-write-impact) now reports `Impact` on Managed writes and previews. `ConfigurationMutationResult` and `OptionsWriteResult` no longer expose `RequiresRestart`. The definition registry is read-only and the scanner resolves inherited behavior and subtree impact once. BuildingBlocks reports class declarations and constructor accessors without changing reload metadata.

- Use `ModuleWebStage.AfterAuthorization` in place of `ModuleWebStage.AfterRouting` for module middleware. Its position is unchanged. Keep native CORS at the [host `pipeline.AfterRouting` callback](skills/monica-infra-hosting/references/host-composition.md#place-native-middleware) before authentication.
- Inspect modules through `MonicaApplication.Modules` and `.Dependencies`. Read `RuntimeSnapshots` for order and use `GetModuleProviders(Type)` with `snapshot.Provider` for provider metadata. The public module instance, generic provider lookup, registry logger, registration summary and convenience order map have been removed.
- Resolve `JobSchedulerFacade` and `OpenTelemetryFacade` from the caller's scope. Scheduler internals, service registration workers, trace and metrics implementations, default execution behaviors, EventBus dispatch adapters, Markdown defaults and Core's wire, discovery, logging and exception adapters are no longer public. Use the module registrations and public provider contracts. Replace direct `JobExecutor` calls in tests with the [scoped test helper](skills/monica-application-unit-testing/references/templates.md#recurring-jobs).
- [DataChannel](skills/monica-infra-messaging/references/data-channels.md) now requires `ChannelOptions`, explicit `Local` and `Peer` endpoints and `ChannelFlow`. Replace builder registrations and untyped payloads with `IChannelReceiver<T>`, directional middleware and `GetWriter<T>()`. Kafka requires explicit wire bytes, keys and headers. Management snapshots use `LocalEndpoint` and `PeerEndpoint`. All channels honor the same drain timeout. Deduplicate redundant TCP feeds in the application. Run lifecycle commands from the host.
- [FileOps](skills/monica-infra-devops/references/fileops-workspace.md) disables writes by default. Opt in with `AllowWriteOperations` only where overwriting files in place is acceptable. Use `OpenDownloadAsync` for one file. Directory and multi-file downloads and their archive API have been removed.
- The [state browser](skills/monica-infra-coordination/references/state-stores.md) starts idle without an explicit query. Set `AutoScanOnOpen` to restore the initial scan. Callers constructing `JobSchedulerOverview` must provide `TotalDefinitionCount` so the workbench can identify incomplete samples. A conflicting pause or resume refreshes the catalog without retrying the action.
- The [Monica archive](https://github.com/Tairitsua/Monica.Archive/tree/main/rag) preserves the retired RAG and knowledge-base modules. Remove their registrations, permissions, chat selections and chunker settings. Existing source files and vector collections are left untouched. Use [agent file search](skills/monica-infra-ai/references/runtime-skills.md) for approved folders or supply an application skill or MCP tool. Rebuild hosts that call `AddReadOnlyFileAccessRoot`. Chat attachments and embedding providers remain available.
- [Terminal](skills/monica-infra-devops/references/terminal-workspace.md) retains at most 4 MiB of UTF-16 text per tail and fails on overlong lines or a full observer backlog. [Skill searches and scripts](skills/monica-infra-ai/references/runtime-skills.md) fail when either stream exceeds 4 MiB of UTF-16 text. Narrow the search or reduce script output.

- Removed `monica-api` from `Monica.Templates`. Run `dotnet new monica-orders --name Acme.Orders` and start the generated host with `dotnet run --project Acme.Orders/Acme.Orders.Api`. Existing generated applications are unaffected.
- Removed `UsePrometheusEndpoint()` and `PrometheusEndpointPath` from `Monica.OpenTelemetry`. `ModuleOpenTelemetry` no longer implements `IWebModule`. Move custom endpoint mappings to the host or a web module. Hosts that serve [Prometheus metrics](skills/monica-infra-observability/references/opentelemetry-metrics.md#prometheus-scraping) now reference the exporter, register it on the existing meter provider and protect their own scrape route. The reference application no longer exposes `/metrics`.
- [JobScheduler execution leases](skills/monica-infra-jobs/references/scheduler.md#coordinator-leases-and-worker-supervision) now default to 45 seconds. Allow a full retry under the startup timing checks. Use `StoreOperationTimeout` for renewals and remove `ExecutionLeaseRenewalTimeout` and `ExecutionLeaseSafetyMargin`. The worker reserves two seconds beyond the cancellation grace period. The longer default can delay recovery after a worker crash by 15 seconds.
- [Managed configuration](skills/monica-infra-configuration/references/options-and-validation.md) requires a unique section per definition in each host. Merge overlapping Managed sections into one options type or give them sibling paths. Remove `DuplicateSectionPathBehavior` and references to `ConfigurationDuplicateSectionPathBehavior`. Registration now rejects conflicts before binding Managed options.
- `ScheduleStartupWork` now completes within service registration. Removed `ModuleStartupWorkBarrier.BeforeHostLifecycle` and `NoBarrier`. Use host lifecycle hooks for work that needs a built provider. Diagnostics report only barriers with scheduled work. See [registration and runtime](skills/monica-development/references/registration-runtime.md).
- Recompile consumers and replace `DisplayMessageException` with [`BusinessException(message, status, technicalDetail)`](skills/monica-infra-execution/references/exception-diagnostics.md). Pass the failure status to the constructor instead of overriding it. Only the display message is public by default. [Transaction commit rules](skills/monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort) are unchanged.
- Remove `source.sourceLinkVersion` from third-party module manifests. The SDK supplies Source Link. [Package inspection](skills/monica-third-party-module-development/references/publishing.md#source-link) verifies public symbol mappings against the repository and commit. Disable Source Link in private builds.
- Define [resource pages and streams](skills/monica-infra-web/references/resource-operations.md) with `pages.From(source, input, project)` and call `PageAsync` or `StreamAsync` on the returned query. Query and ordering inputs implement `IHasRequestLimitedResult` and rows are reference types. Opt into entity field selection with `WithRequestedFields()` or pass `modelQuery.CreateProjection(selection)` to `SelectedPageAsync`. Update custom query providers accordingly. Replace `ApplyDefaults` with `GetMaxResultCount`. Paging leaves the request unchanged and full rows always use the entity count. Remove calls to `FeatureSetting.ShouldJumpCount`.
- JobScheduler matches triggered replays against the original availability time even after a retry or lease recovery. Omit `AvailableAtUtc` when replaying an older execution without a stored initial time. An explicit time on such a record is rejected.
- `IStateStore.TrySaveStateWithETagAsync` returns the outcome and the version from one conditional write. Discard the version when only the outcome matters. Removed `TrySaveStateWithETagWithoutReadBackAsync`, the two store base classes and the unused ETag exception types. Implement provider interfaces directly. Memory entries are internal, stored nulls count as present and conditional deletes return false for absent keys.
- Logging UI exports use the current reader. Removed `LoggingService`, the host buffer and `/logging-ui/current/export`. Create and dispose custom readers through `LogReadingSessionFactory`. Use `GetSnapshot()` for reader state and `LogFileQueryService` for files. See [logging](skills/monica-infra-observability/references/logging.md).
- Removed `IDistributedStateStore.QueryStateAsync`, `Monica.StateStore.Queries` and `EStateStoreCapabilities.QueryState`. Use key or bulk reads, or scan keys on providers that support it. See [state stores](skills/monica-infra-coordination/references/state-stores.md).
- `RequestValidationException` now takes the validation results only. Read `ValidationErrors` for field details. The other constructors and mutable log level have been removed.
- Removed lifetime markers, exposure attributes, automatic alias forwarding and the associated DI options and findings. Register ordinary services on `IServiceCollection`. Repository, Application, Mediator, EventBus and MVC modules now own [building-block lifetimes](skills/monica-infra-hosting/references/dependency-injection.md#constructor-injection-and-lifetime). Custom repositories are scoped. The DI workbench inspects the final service collection.
- Removed `ICachedServiceProvider`, `CachedServiceProvider` and the public context accessor. Pass the native scoped `IServiceProvider` to repository contexts and inject collaborators directly into repositories. Transients follow their registered lifetime. The default audit setter is scoped. Use `AddDependencyInjection()` only for descriptor diagnostics.
- Monica no longer ships MudBlazor or the `Monica.UI` package. Remove `AddUI()`, MudBlazor providers and legacy asset links. Register product pages with `AddUIHost(...)`. Workbench modules compose `Monica.UI.Console` automatically. Move Console navigation contributions to `AddUIConsole(options => options.ConfigureNavigation(...))` and add `AddUIShell()` only for shared navigation.
- Product and Console have separate documents and circuits. Keep each page assembly on one surface and protect unsaved drafts before leaving. A workbench can change focus mode in place. Replace MudBlazor controls, parameter types and theme variables in custom pages. Rebuild all consumers and publish the executable with its static assets. See [UI composition](PACKAGE_README.md#choose-a-ui-surface) and [host registration](skills/monica-infra-ui/references/application-hosting.md).
- Configure redirects with `AddUIHost().AddRouteRedirect(...)`. Move host imports to `Monica.UI.Hosting`, `Monica.UI.Routing` and `Monica.UI.Authorization`. Inject `IPageAccess` for admission checks. `Monica.UI.Shell` belongs to Console.
- Set `RequiresAspNetWebAssets` to `true` in Web executables that host UI from referenced libraries. Restore again before publishing. Custom documents need `<ImportMap />` after the base URL and before module scripts, and `Assets[...]` for module URLs. A mixed host must [assign its isolated entry styles](skills/monica-infra-ui/references/application-hosting.md) to one document. Set `EntryStyleSheetSurface` when ownership cannot be inferred.
- For [embedded comparisons](skills/monica-ui-components/references/diff.md), register Console and use `Monica.UI.Diff.IDiffHighlight` in place of `AddDiffHighlight()`, `ModuleDiffHighlight` and `DiffHighlightFacade`. Handle `DiffResult.TooLarge` separately from equal text. The caller authorizes both inputs. Remove the standalone `AddDiffHighlightUI()` page and the `Monica.Utilities.UI` reference.
- Replace `MoDotDistribution`, `MoRankedLedger`, `MoSpine`, table persistence helpers and the former stack, grid and text utility classes with [supported Console markup](skills/monica-ui-components/references/visual-components.md#native-workbench-markup) or feature-owned markup and state. Built-in themes, stored theme IDs and fonts are unchanged.
- Inline Markdown links now default to `MoMarkdownUnderline.Always`. Applications that provide their own visible link treatment can select `Hover` or `None` through `MoMarkdownStyling.Link.Underline`.
- Removed `Monica.Tool` and its extension methods. Remove the package reference and imports. Use .NET APIs such as `string.Join`, `string.IsNullOrWhiteSpace`, ranges, LINQ and `System.Text.Json` directly. Pass `values ?? []` where a missing sequence represents an empty one.
- Markdown catalogs and `MarkdownFacade.GetDocumentTreeAsync` now use `Monica.Markdown.Models.MarkdownDocumentNode`. ModelQuery reads `EnumAliasAttribute` from `Monica.ApplicationModel.ModelQuery.Annotations`. For bounded diagnostic output use `Monica.Core.Diagnostics.DiagnosticFormatter.Format`. Type display helpers live in the same namespace and enum labels in `Monica.Core.Localization`.
- **Breaking:** Implement `IAuditedEntity.ApplyAudit` for custom audit fields or derive from `FullAuditedEntity<TKey>`. Its common base is now `FullAuditedEntity`. Constrain single-key consumers to `IEntity<TKey>`. The injectable setter, field-based auditing, automatic integer versions, synchronization setter and reflection helper have been removed. Use `IPersistencePolicy` for application-specific storage rules. The creation-time ordering, soft-delete and concurrency contracts remain independent.
- `Monica.Repository` discovers public entity sets directly. Register custom repositories through DI. The registrar hierarchy, `UseDbFunction`, generic filter hooks and unused entity helpers have been removed. See [entity conventions](skills/monica-infra-persistence/references/repositories.md#apply-entity-conventions) for named soft-delete filtering and JSON properties.

- Applications use a unified domain and role model. Host placement is a deployment decision. Use [application architecture](skills/monica-application/SKILL.md), [deployment](skills/monica-application-deployment/SKILL.md) and [execution](skills/monica-infra-execution/SKILL.md) together when moving an operation.
- The Framework distribution contains Skills and their release metadata. The independently versioned [Guide client](https://monica.dpdns.org/downloads) can install the bundle for a project. The Framework archive contains no Guide executable.

- Library projects moved from the repository root into 16 vertical pillars under `src/<Pillar>/<Package>/`. `Monica.Experimental` remains in the solution under `experiments/` but is not a framework package. Every `Monica.*.UI` package sits beside the runtime it extends and uses a `RootNamespace` equal to its package ID. Repositories that consume Monica from source reference `src/<Pillar>/Monica.<Name>/Monica.<Name>.csproj`.
- See [Migration](#migration) for package splits, merges and renames.
- Test projects were consolidated into 12 suites under `tests/Test.Monica.*`.

### Migration

- Replace `ChatFacade.ContinueApprovalAsync` with `ContinueApprovalsAsync(session, [new ChatApprovalDecision(approvalId, approved, reason)], ct)`. For parallel calls, pass the full batch. Use `ChatApprovalCard` and `ChatApprovalDialog` for both tools and scripts. Replace direct runner calls to `RunAsync` and `StartStreamAsync` with `SendAsync`, `EditAsync`, `RetryAsync` or `CompactAsync`. The runner now supplies the title previously generated by `ChatProviderResolver.GenerateSessionTitle`.

- Grant `HealthCheck.View` to authorized health readers. Read local role evidence through `ServiceDiscoveryFacade.CaptureTopologyAsync()`. Update imports for the probe records and supply the recorded `StatusCode` when constructing snapshots.
- Reference `Monica.AI.Mcp` for MCP hosts. Replace skill-server overrides and exposure switches with `AddMcp().Publish("project", tools => tools.IncludeSkills())` and configure `Mcp.Invoke`. Register `AddAISkillSystem()` separately for chat. Use `McpCapabilityEntry.HostExposureActive` for exposure and `SetEntryEnabledAsync` for runtime narrowing.

- Replace `StaticAfterStartup` with `ConfigurationReloadBehavior.RequiresRestart`. Read `node.ReloadBehavior` for the effective declaration and `definition.ResolveImpact(path)` for a write. Replace Managed restart flags with `RestartRequired`, `NeedsReview` or `OnlineReloadable` and handle an absent impact when no write committed. Keep checking post-commit warnings. Declare settings through `[Configuration]` instead of calling `IConfigurationDefinitionRegistry.Register`. In BuildingBlocks use `Kind` and `DeclaredReloadBehavior` on configuration details, and `Options`, `Snapshot` or `Monitor` on each usage.

Packages that no longer exist, and where their contents went:

| Retired package | Replacement |
| --- | --- |
| `Monica.Framework` | Seeding in `Monica.JobScheduler`, change-tracking contracts in `Monica.ApplicationModel`, change-tracking persistence and the ChainTracing EF interceptor in `Monica.Repository`, ChainTracing core in `Monica.ChainTracing` |
| `Monica.UI` | `Monica.UI.Host` owns hosting and page admission. `Monica.UI.Console` owns operator components and the optional Shell. `Monica.UI.Primitives` and `Monica.UI.Content` provide optional interaction and Markdown support. Kernel diagnostics live in `Monica.Core.UI`. |
| `Monica.Application.UI` | Compose `AddUIHost()` with `AddApplication()` for local execution or `AddApplicationInvocation()` for generated clients. |
| `Monica.Testing.UI` | Replace `TestThemeState` with `new ThemeState(Options.Create(new ModuleUIConsoleOption()))`. |
| `Monica.Framework.UI` | Dependency injection, ObservableInstance, and ExecutionPipeline workbenches in `Monica.Core.UI`, seeding in `Monica.JobScheduler.UI`, and the other workbenches in `Monica.EventBus.UI`, `Monica.Logging.UI`, `Monica.BuildingBlocks.UI`, and `Monica.WebApi.UI` |
| `Monica.Framework.Generators`, `Monica.Generators.AutoController` | `Monica.Generators` (`src/Tooling/Monica.Generators/build/Monica.ApplicationCatalog.targets` replaces the old targets file) |
| `Monica.Invocation` | `Monica.Application` (`Monica.Application.Invocation.*`) |
| `Monica.ModelQuery` | Reference `Monica.ModelQuery` for the runtime and `Monica.ApplicationModel` for the `Monica.ApplicationModel.ModelQuery.*` contracts |
| `Monica.DependencyInjection` | `Monica.Core` (`Monica.Core.DependencyInjection.*`) |
| `Monica.Kafka.Management` | `Monica.EventBus.Kafka` |
| `Monica.Kafka.Management.EfCore` | `Monica.Kafka.EfCore` |
| `Monica.DataChannel.Network` | `Monica.DataChannel` |
| `Monica.StateStore.StackExchange` | `Monica.StateStore.Redis` (`Monica.StateStore.Redis.*`) |

Namespaces follow the owning package and folder. A type's namespace is its package ID plus its folder path, with the exceptions listed in `skills/monica-architecture/references/module-layout.md`. The renames that matter most when updating `using` directives:

- `Monica.Framework.Seeder.*` became `Monica.JobScheduler.Seeder.*`; `Monica.Framework.ChainTracing.*` became `Monica.ChainTracing.*` (EF interceptor: `Monica.Repository.ChainTracing.*`); `Monica.Framework.ChangeTracking.*` became `Monica.ApplicationModel.ChangeTracking.*`.
- [Single-workbench packages](skills/monica-architecture/references/ui-layout.md) drop the redundant `UI*` folder. For example, use `Monica.EventBus.UI.Components`, `Monica.DataChannel.UI.Abstractions` and `Monica.Kafka.UI.State`. Multi-workbench packages keep feature names such as `Monica.Core.UI.ExecutionPipeline` and `Monica.Profiling.UI.MemoryDiagnostics`. Page types now use names such as `SystemInfoPage`. Routes, permissions, navigation IDs, localization keys and the EventBus test topic keep their existing values.
- Replace `AddEventBusKafkaUI()` and `AddMemoryAnalysisUI()` with `AddKafkaUI()` and `AddMemoryDiagnosticsUI()`. Their modules are `ModuleKafkaUI` and `ModuleMemoryDiagnosticsUI`.
- Keep `Monica.JobScheduler.ServiceDiscovery.UI` as an optional adapter for scheduler discovery.

Other breaking changes since rc.15 are listed by commit in the generated release notes.

## [1.0.0-rc.15] - 2026-10-17

### Added

- A shared JSON viewer and editor with syntax colors, strict validation, explicit formatting and minification, original-source copying, optional line numbers, and theme-aware presentation across operational UIs.
- Separate state-store provider and data workbenches, plus independently refreshed configuration source and storage pages.
- Unified Monica Guide engine, wizard, and CLI bundles for Windows, Linux, and macOS, with immutable capability knowledge and verified skill installation.
- Shared local SVG icons, Clock-based page time formatting, and consistent diagnostic instruments, content states, and responsive navigation.

### Changed

- JobScheduler now uses owner-local durable scheduling with unified store contracts, operational policy editing, and richer execution evidence.
- Configuration revisions follow semantic state, and one host-owned disclosure setting controls sensitive-value presentation while preserving annotations and write validation.
- ProjectUnit source analysis shares solution loading and compilation snapshots instead of repeating workspace work for individual inspections.
- Module, AI, repository, messaging, and DevOps workbenches use the common Monica visual language and operational access boundary.

### Fixed

- Guide release smoke checks resolve the executable from the bundle manifest instead of assuming an obsolete directory, and retain failed command diagnostics.
- Configuration source inspection retains sensitivity controls when moving into its own page; JSON drafts retain their analysis and apply gates.
- Chat composer sizing, document navigation, empty-state alignment, provider selection, hover feedback, shell scroll containment, and built-in theme scrollbars are consistent across viewport sizes.

### Migration

This candidate includes breaking changes to scheduler ownership, configuration and state-store contracts, operational UI access, page time formatting, and ProjectUnit source analysis. Follow the current owning references under `skills/monica-infra-*/` and the generated release notes before upgrading a consumer; release candidates may change these contracts before `1.0.0` stabilizes.

## [1.0.0-rc.12] - 2026-08-08

### Added

- A schema-validated bilingual Monica Guide bootstrap contract for Codex and Claude Code, with explicit application and extension-author goals.
- Immutable, revisioned module diagnostics snapshots, sanitized baseline exports, lazy assembly inventories, and a five-section Module System observability workbench.
- One-pass structural type discovery with typed stage metrics, bounded startup-work scheduling, optional performance budgets, and causal blocking diagnostics.
- Automatic bounded catalogs for every public module-option property, with attribute or host-policy sensitivity marking and Development-only sensitive-value reveal.
- Immutable `MonicaConfigurationInputPlan` declarations that share one store composition, section-path convention, and ordered managed JSON sources across bootstrap configuration, startup option loading, and runtime module composition.
- `ModuleMcpOption.CreateHttpEndpointPath` as the canonical projection from a configured MCP base route to one logical server endpoint.
- `ProjectUnitSourceAnalysisContract.DiscoverableUnitTypes` as the canonical set of roles the source analyzer can emit.

### Changed

- Monica Guide now treats an explicit immutable tag as authoritative, derives its channel consistently, validates repository and global-release constraints before apply, and diagnoses newer release schemas with an exact reinstall path.
- Agent Skill release metadata now records human-readable per-skill revisions alongside immutable digests; ordinary CI validates revision accounting while only the release workflow publishes revisions and channel pointers.
- Module composition now uses host-bound `ModuleRegistration<TModule, TOptions>` extensions, option-free `Describe(ModuleDescriptor)` graph declarations, startup-frozen options, and `DeclareTypeDiscovery(...)` plans.
- Module identity, dependency ordering, option access, web capability, host requirements, and diagnostics are derived from the compiled host-owned module graph.
- Startup effective-options loading now uses `BuildBootstrapConfiguration(...)` and `EnsureEffectiveOptionsSnapshot[Async](...)`, while `AddConfiguration(inputPlan)` applies the same immutable inputs to the runtime module graph.

### Fixed

- CI now separates parallel compilation from project-serial test execution, while deliberate blocking probes share one exclusive xUnit collection so unrelated tests cannot starve their workers.
- Release history resolution now skips tags that never produced a GitHub release while still requiring the latest published skill index, so a failed candidate cannot truncate release notes or block the next candidate.
- Concurrency stress tests now use test-owned completion signals instead of worker-side timeouts, preventing runner thread-pool starvation from being reported as framework startup-work failures.
- Module startup metrics now publish the tracked application duration deterministically during immediate host shutdown on .NET 10.
- ProjectUnit source analysis contract v3 now matches runtime discovery for direct `ExcludeFromBusinessTypeDiscovery` annotations and non-inherited `Configuration` annotations, preventing excluded or inherited-only source types from leaking into persisted catalogs.

### Removed

- The repository-specific `supervise-subagents` skill; use the host's native collaboration primitives instead of a Monica-owned orchestration wrapper.
- Legacy `Module*Guide` composition objects, the `DiscoverTypes(...)` callback, and fragmented mutable module-inspection contracts.
- Low-level `IMonicaEffectiveOptionsReader`, `MonicaEffectiveOptionsReaderConfiguration`, and `CreateEffectiveOptionsReader(...)` APIs, plus direct module registration for configuration stores or managed JSON sources; declare those inputs through `MonicaConfigurationInputPlan` instead.

## [1.0.0-rc.8] - 2026-08-05

### Changed

- Agent Skill file manifests now normalize repository-relative POSIX paths before applying unsigned UTF-8 ordinal ordering.
- Release workflows now require the tag-derived version, `Directory.Build.props`, and template package versions to match before build and publication.

### Fixed

- Immutable Agent Skill archives independently recompute aggregate and per-skill digests from archived bytes, including prefix-colliding skill names.
- Archive manifests and ZIP entries are emitted and verified in one canonical path order, preventing producer/consumer digest drift.

## [1.0.0-rc.7] - 2026-08-05

### Added

- Canonical Monica Guide distribution with profile selection, diagnostics, transactional installation, and deterministic Codex and Claude Code discovery.
- Immutable Agent Skill release artifacts with per-file digests, per-skill revisions, change origins, and additive release-history validation.
- Multi-package third-party module repository scaffolding with optional OCI provider images and CPU/NVIDIA validation gates.

### Changed

- Agent Skills now use the canonical `skills/monica-*` ownership tree and versioned catalog; legacy compatibility folders and destructive synchronization commands are removed.
- Configuration change-impact analysis now accepts exact definition/path targets, reports parameter-level affected services, and requires UI confirmation before saving.
- Configuration rollback previews are fingerprint-bound and remain stable across concurrent state changes.
- The Kafka management workspace now uses responsive operational surfaces and isolates per-member consumer-rate calculations.
- Release validation treats package IDs case-insensitively and verifies a fresh immutable-tag skill installation before publication.

### Removed

- Superseded repository-owned Monica skill copies and obsolete UI design prototypes.

## [1.0.0-rc.6] - 2026-08-03

### Added

- A first-class third-party module ecosystem standard, compatibility mark, package validator, and scaffolding skill.
- Publisher-owned module keys in the form `<Publisher>.Monica.<Module>[.<Feature>...]`, including case-insensitive collision detection.
- Module-owned UI navigation localization so independent packages can resolve labels from their own resource catalogs.
- Generic Host lifecycle support for hosted-service observability, EventBus auto-discovery, and execution-timing aggregation.
- Checkpointed concurrent module startup work with host-lifecycle barriers and critical-path composition diagnostics.
- Typed ProjectUnit runtime catalogs, status dashboards, and source analysis.
- A unified ProjectUnit execution pipeline and runtime catalog.
- Kafka consumer-group partition metrics and topic throughput snapshots.

### Changed

- `ModuleKey.Create(...)` now validates the publisher-first ecosystem grammar and reserves official `Monica.*` identities for built-in module keys.
- Monica composition now completes at service registration for Generic Hosts and at endpoint mapping for Web hosts, with startup validation for incomplete Web pipelines.
- Hosted-service diagnostics and checkpoints identify runtime instances explicitly, including multiple keyed services of the same concrete type.
- EventBus batch mutations are cancellable and transactional, and auto-discovered subscriptions are owned and cleaned up by the Host lifecycle.
- Configuration activation batches schema analysis and state reads, supports fingerprint-bound rollback, and manages retired definitions.
- Object Mapping uses the current Mapster compiler, supports fail-fast compilation, and caches runtime mappers per scope.
- Kafka administration and consumer diagnostics provide safer native-client handling and responsive operational views.

### Fixed

- Generic Hosts now own and dispose Monica composition state even when they are built but never started.
- Mediator handler activation is preserved after dependency-injection simplification.
- Dapr subscriptions retry transient delivery failures and isolate dead-letter topics per source.
- Markdown viewer resources, AppBar menus, and UI icon geometry follow component and interaction lifecycles correctly.
- Kafka performance sampling avoids native crashes while retaining current per-topic observations.

### Removed

- DynamicProxy-based dependency-injection interception.
- `ModuleExecutionTimingOption.ExposeExecutionTimingEndpoints`; use the shared `EnableMinimalApi` option instead.

## [1.0.0-rc.5] - 2026-07-22

### Added

- Host-bound `builder.AddMonica(monica => ...)` composition with deterministic module-graph validation.
- Stable, Integrations, and Labs package tiers with CI-enforced dependency direction.
- A dedicated `Monica.ProjectUnits` package, official `Monica.Templates`, and the Ordering reference application.
- Host-scoped Object Mapping and ProjectUnits facades for Minimal API and UI consumers.

### Changed

- Logging, localization, JSON serialization, mapping, ProjectUnits, AutoController configuration, DataChannel pipelines, scheduler time zones, and runtime catalogs are owned by each host.
- `Monica.Framework` is a focused application package instead of an all-dependencies bundle.
- RPC client helpers now live in `Monica.WebApi`, alongside the transport feature they configure.
- AutoController exports RPC metadata from the exact compiled producer assembly, skips IDE design-time builds, and writes deterministic producer-specific output.
- `Microsoft.OpenApi`, `System.Security.Cryptography.Xml`, and the SQLite native bundle were upgraded to supported releases with published security fixes.
- Authentication accepts access tokens from the `Authorization` header by default; query-string tokens require an explicit, path-scoped opt-in.
- Configuration persistence and Entity Framework integration now use deterministic, warning-free schemas and read-only serializer options.
- Unhandled-exception responses are safe by default; stack traces and request snapshots now require an explicit trusted-development opt-in.
- Template and reference hosts expose ASP.NET Core health checks instead of hardcoded health payloads.

### Removed

- Ambient `Mo` registration, `builder.UseMonica()`, `Mo.RegisterInstantly(...)`, and process-wide `LogManager` state.
- The unauthenticated JWT decode endpoint and global query-string token extraction.
- Global mutable clock, DataChannel, principal, localization, JSON, mapping, and runtime-environment state.
- AutoController's source-scanning RPC metadata bootstrap; producer assemblies are now the only metadata authority.
- Unused process-wide debug helpers and the unbounded delayed-task scheduler.

## [1.0.0-rc.2] - 2026-05-09

### Added

- Global Monica application defaults, including the root `Mo.ConfigApplication(...)` API.
- Monica endpoint metadata and endpoint port constraints for Monica-owned routes.
- OpenTelemetry metrics dashboards and in-process collector support.
- SignalR send diagnostics with method-level metrics and target drill-downs.
- Terminal and read-only file access capabilities for AI-assisted workflows.
- Monica UI localization skill guidance and validation support.

### Fixed

- Static web asset behavior for NuGet package consumers.
- UI shell setup for static web assets.
- Snapshot summary resource service name and version display.
- SignalR dispatch proxy compatibility by allowing runtime proxy derivation.

## [1.0.0-rc.1] - 2026-05-06

### Added

- First public release candidate for the Monica modular .NET infrastructure framework.
- Typed DDD ProjectUnit conventions for application services, request DTOs, domain services, entities, repositories, domain events, configurations, recurring jobs, and triggered jobs.
- Composable infrastructure modules with the unified `Mo.Add*()` registration pattern.
- JobScheduler modules for recurring jobs, triggered jobs, metadata persistence, execution history, concurrency coordination, and dashboard UI.
- Built-in Blazor operational dashboards on top of `Monica.UI`.
- Configuration, Repository, WebApi, Logging, EventBus, StateStore, AI, Dapr, SignalR, Office, Profiling, and utility module families.
- Source generator packages for framework and AutoController workflows.
- Bundled agent skills under `.claude/skills/` and `.agents/skills/`.
- Bilingual README content and GitHub-hosted demo video reference.

### Notes

- This is a release candidate. APIs may still change before `1.0.0` stable.
- NuGet packages target .NET 10.
- `Monica.Experimental` and example projects are not intended for NuGet publishing.
