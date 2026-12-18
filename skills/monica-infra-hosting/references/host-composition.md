# Compose a Monica host

Unconfigured operational permissions fail closed. The optional XML documentation cache endpoints require `XmlDocumentation.View` to inspect and `XmlDocumentation.ClearCache` to evict.

`AddJsonSerialization()` writes `long` values as invariant decimal strings to preserve precision. It accepts JSON integers and invariant integer strings. `Guid?` accepts JSON `null` or a valid UUID string and writes lowercase D format. A cleared selector should send `null`. Empty strings, numbers and malformed UUIDs raise `JsonException`.

Set `EnableEnumFormatValue` to use `[EnumFormatValue("V/F")]` in JSON. Ordinary enum names (case-insensitive) and numbers take precedence over exact, nonempty format values. Unknown text and out-of-range numbers raise `JsonException`. Use JSON `null` for an absent nullable value.

Page payload properties follow the host's JSON naming policy. The default writes keys such as `totalCount` and `currentPage`. If you override the naming policy through `AddJsonSerialization(options => options.ConfigureSerializer(...))`, configure the same policy on HTTP producers and typed consumers. For page semantics, see `$monica-infra-execution` → `references/results.md#pagination-and-aggregation`.

`AddClock(options => options.LocalTimeZone = CommonTimeZone.China)` selects deployment wall time for audit stamps and page timestamp display in `$monica-ui-components` (`references/time-display.md`). Import `Monica.Core.Clock` for the enum. An unset Clock zone uses UTC; UI display does not use the server operating-system timezone. Service Discovery and observable-instance observation labels follow this same UI policy without changing lease or freshness calculations.

Monica composes one host-owned module graph before the .NET host is built. A module registration declares dependencies and features, so select a public `monica.Add...()` extension for each capability and let composition validate its graph. Web endpoints belong to a Web host; generic hosts keep non-Web services without endpoint mapping.

`AddXmlDocumentation()` caches loaded XML documents and misses. Deploy the generated XML beside the assembly. After replacing or adding a file, call `IXmlDocumentationService.ClearCache()` before looking it up again. `GetCachedDocuments()` returns read-only metadata for loaded documents.

Fluent module calls keep the original registration. Use `registration.Require<TDependency>()` for a hard dependency or `registration.AfterIfPresent<TDependency>()` for ordering only. Configure another module inside the synchronous callback of `registration.Require<TDependency, TOptions>(dep => dep.Configure(defaults))` or `registration.Include<TCompanion, TOptions>(provider => provider.Configure(defaults))`. A companion adds no dependency or ordering edge. A subsequent `.Disable(...)` or `.Configure(...)` still targets the original module. For intrinsic relationships, see `$monica-development` (`references/registration-runtime.md`).

`Monica.Core` bundles two composition errors. `MO2001` flags direct use of unbound module state in a constructor or `Describe`. `MO2002` flags `async void` lifecycle methods and async callbacks passed to synchronous composition APIs such as `AddMonica`. For builder and registration extensions, the check covers single-argument callbacks receiving module options, a registration, or the builder. Other event callbacks on these extensions are outside the rule. Move asynchronous work to a [hosted service](hosted-services.md) or runtime operation. Async route handlers inside a synchronous endpoint registration are valid.

## Start with the host boundary

Use [unified debug mode](debug-mode.md) for `Application:DebugMode`, its startup-frozen lifetime, participating diagnostic capabilities, and independent authorization/sensitive-value policies.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
{
    monica.ConfigureApplication(options => options.AppName = "My application");
    monica.AddModuleSystem();
    monica.AddDependencyInjection();
    monica.AddHostedService();
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

Call `AddMonica(...)` once per builder. Its callback is synchronous. After it returns, Monica prepares the application authority and executes its domain/role registrations before sealing and validating the final graph; `AddMonica` itself completes all registration before `Build()`. On a Web host, call `UseMonica()` before `MapMonica()`, once each on that app, before starting. `UseMonica()` builds Monica middleware around routing and `MapMonica()` maps module endpoints. With `Host.CreateApplicationBuilder`, register through `AddMonica(...)`, then build and start without Web calls. A module that requires Web hosting fails composition there; a Web-capable module can still provide its ordinary services if its optional Web features are left off. Use the `MonicaStartup` overload only when application-startup timing observation is needed.

Module diagnostics use the composition factory before build and the host's `ILoggerFactory` at runtime. On web hosts, Monica enforces a Warning floor for `Microsoft.AspNetCore.Hosting.Diagnostics` to prevent built-in request events from disclosing query strings. For safe per-request summaries, see `$monica-infra-observability` → `references/logging.md`.

`Application:AppId`, `Deployment:Scope`, and the boolean `Application:AutonomousWork` are canonical scalar startup inputs. Code may supply their fallback values through `ConfigureApplication` when those inputs are absent; conflicting values fail composition. AutonomousWork defaults to true, including in a standalone host. False holds unsolicited shared/environment work while retaining passive calls and eligible native manual operations. ApplicationModel supplies the current deployment's AppName before other modules validate options. Identity, execution policy and discovery are frozen before domain/role callbacks, including through retained option references. Those callbacks may add modules and services, but cannot change identity, topology, discovery or source selection. Standalone hosts retain their code-configured identity and ProjectName fallback.

`ITypeActivationPolicy.GetActivation(implementationType, kind, registrationOwner)` derives Disabled, Manual or Automatic; applications do not maintain separate lists for those modes. A role placed elsewhere is Disabled for autonomous work. A locally placed role is Manual when AutonomousWork is false. Included ordinary services and handlers remain available, and endpoints remain selected by placement. `[ProcessLocal]` in `Monica.Core.TypeDiscovery.Annotations` applies only to finite seeder/hosted initialization that changes process memory, including initialization needed by passive implementations placed elsewhere. It permits read-only inputs, never shared writes, claims, publication or continuous work; native dependency/readiness checks still apply.

Framework extensions use `ModuleCompositionContext.Application` for the frozen policy and `RegistrationOwner` for per-contribution provenance. Evaluate each context, store, channel or workload independently. `Composition.AdmitHostedLifecycle(existingDescriptor, actualImplementationType)` is reserved for module-owned lifecycle and explicit-execution coordinators whose resources are independently gated. Ordinary held hosted descriptors are removed before host construction without invoking factories. `MonicaApplication.ActivationResources` retains immutable resource observations, including opaque factories. Modules update their own stable keys through `RecordActivation` and can supply the publishing `ModuleType` and a standard `ReasonCode` alongside the safe authored explanation. `ModuleDiagnosticsFacade.GetResourceActivationsAsync()` projects safe type names, portable module IDs, and standard reason codes independently of the immutable startup snapshot. The Overview shows the current mode and reason with an explicit refresh. The host logs its held resource list once at startup. These observations carry no authority to start work and supplement each capability's native readiness state.

The MCP module's admitted startup lifecycle reads Skill exposure state without writing it, even in Manual mode. Explicit input transports use the resulting fixed exposure; external Skill MCP remains opt-in (see `$monica-infra-ai`, `references/mcp.md`).

This small host is a composition example, not a requirement to install all three modules everywhere. `AddModuleSystem()` gives a graph and option-diagnostics facade; `AddDependencyInjection()` adds scoped service caching and container diagnostics; `AddHostedService()` adds Monica worker state and heartbeat observation. A module may require another module automatically, so diagnose the resulting graph through `ModuleDiagnosticsFacade` rather than assuming registrations are independent. Configure type discovery for assemblies containing application services, controllers, and other discovered types; a missing assembly can look like a missing module or registration. A unified business host keeps every core and role implementation included in its artifact in discovery, then uses the [application model](application-model.md) to select autonomous entries. Do not filter discovery down to active roles: ordinary Local calls may need included implementations owned by inactive roles.

When a discovered handler uses a closed generic event or request, Building Blocks derives its structural shape from the generic definition already present in the host's discovery scope. Include the contract assembly as well as the handler assembly; a missing or excluded definition remains a diagnostic. This catalog relationship does not register services or expand other modules' discovery matches. Module authors can reuse the host-owned definition's cached `BusinessTypeShape.MakeGenericType(...)`; see the type-discovery contract in `$monica-development` (`references/registration-runtime.md`).

The live `TypeDiscoveryQuerySummary.Criteria` describes the compiled structural query with condition kinds and CLR type names. The UI groups each distinct compiled query under every consuming module. Those per-module match totals can overlap because shared queries are evaluated once. The portable baseline retains counts and consumers while omitting the criteria tree.

`ConfigureModuleSystem(...)` controls host-wide endpoint and diagnostic defaults. Optional management routes require `UseManagementApi()` on a supporting module registration. The feature requires an ASP.NET Core host and retains the module’s permission checks. `MonicaEndpointPort` can restrict Monica-owned endpoints to one local port. By default, setting it also adds an HTTP listener; set `AutoAddMonicaHttpListener = false` when deployment or Kestrel owns the binding. `AddModuleSystem()` exposes bounded option values through `ModuleDiagnosticsFacade`: ordinary values are visible by default, sensitive values are redacted. `ConfigureModuleOptionDiagnostics<TModule,TOptions>` adds host-owned sensitivity rules; `RevealSensitive` is accepted only in Development. The graph uses module `Type` identity; rendered module keys are diagnostic labels, not registration keys.

`RecordKeyedServiceKey` records the module that declares an exact non-null DI key, including an empty string or whitespace. `ModuleOptionProfileSelector.NamedOrDefault` keeps that original key in the diagnostics result and explicitly reports default fallback when there is no matching option profile. Strict named profile selection still requires a nonblank profile name.

With `AddModuleSystem()` and `ModuleSystem.View`, call the scoped `ModuleDiagnosticsFacade.ExplainModuleAsync(module.ModuleKey, cancellationToken)` for a module from the host snapshot. Use `ModuleKey.Id` to correlate JSON results. Compare the first declaration with one shortest root path, follow the disable chain, and inspect feature names and option contributors in application order. The read never evaluates option values. `ModuleSystem.ViewCatalog` alone cannot read this provenance.

If startup fails before the facade is available, inspect `ModuleRegistrationException.Failures` for the module ID, inclusion path and missing features. Check the provider selection on the named dependency or the required host kind. For discovery failures, verify the assembly scope. When a service resolves but a route does not, check the web lifecycle and the module's explicit HTTP registration before adding another registration. See `examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api/Program.cs` for a configured host.

Set the deployment scope in `Deployment:Scope` and place roles under AppIds in `Deployment:Applications`. Native modules read the frozen scope through `IMonicaApplicationOptions.DeploymentScope`. See [application placement](application-model.md) for validation and role activation.

## Select startup inputs

Supply ordinary host configuration sources before calling `AddMonica`. Monica captures the startup source snapshot before invoking its callback. A typed `[Configuration("Section", Kind = ConfigurationKind.Startup)]` value read with `monica.GetStartupOptions<T>()` uses that snapshot, validates immediately, and remains fixed until restart. Include `using Monica.Configuration.Bootstrap;` for the reader. Use this for provider selection, connections and module composition; managed settings belong to runtime services. See [configuration input ownership](../../monica-infra-configuration/references/bootstrap-and-stores.md) for the store boundary and [options validation](../../monica-infra-configuration/references/options-and-validation.md) for the typed contract.

Set `Application:EnvironmentFiles` to an ordered list of private JSON paths when selecting the environment that a process connects to. Paths resolve against the host content root, and every selected file must exist. With the standard .NET host configuration, priority from low to high is application JSON, environment-specific application JSON, the selected files, Development user secrets, environment variables, and command-line arguments. Later selected files override earlier ones. The host environment name still controls Development features independently of those connection inputs.

The selected file list comes entirely from its highest-priority contributing provider; a one-file launch override replaces a lower three-file list. Explicit empty or invalid values do not cause fallback. Selected files cannot include another `Application:EnvironmentFiles` list or values owned by a managed definition. Invalid file reloads keep the last accepted file contents. Accepted reloads may update live configuration consumers, while Startup options retain the running value and expose changed candidates in configuration diagnostics. Selecting a different list requires restart. For a custom pipeline without an identifiable appsettings boundary, call `builder.SetMonicaEnvironmentFileInsertionIndex(index)` after supplying ordinary sources and before `AddMonica` (`Monica.Core.Configuration`). The index identifies the source before which files are inserted; the source count appends them. An unidentifiable boundary fails composition instead of guessing. `MonicaApplication.Composition.EnvironmentFileDiagnostics` records accepted revisions and rejected reloads without configuration values.

## Module System workbench

Register `monica.AddModuleSystemUI()` from `Monica.Core.UI` in a Web host. This brings in the Console surface. Add `monica.AddUIShell()` only when the host wants shared navigation. Grant either permission independently or both for the complete workbench. The dashboard and catalog are separate components. Only the declared sections below are routable.

| Grant | Pages and evidence |
| --- | --- |
| `ModuleSystem.ViewCatalog` | `/module-system-dashboard/dependencies` and `/module-system-dashboard/permissions`. `ModuleDiagnosticsFacade.GetCatalogAsync()` returns module identities, capabilities, direct edges, counts, timings and compiled permission metadata. Catalog readers see reason codes without policy sources, raw diagnostic messages, option values or exports. |
| `ModuleSystem.View` | `/module-system-dashboard` opens Overview. Its explicit section routes end in `/overview`, `/performance`, `/modules` and `/discovery`. Allows raw snapshots, cross-workbench option inspection, assembly inventory, activation records and exports. With both grants the graph opens the module drawer and the permission table shows rule sources. |

With mixed origins, select an Overview count to filter declared modules. Combine origin with Core, Web or UI. Dependencies highlights matching active nodes and retains their edges. Details always show the origin.

The snapshot, catalog, explanation and export derive `ModuleOrigin` from naming conventions. Framework uses a `Monica.*` assembly and the exact `Monica.Modules` namespace. Ecosystem uses a publisher-prefixed assembly like `Acme.Monica.Reports` and its matching `Acme.Monica.Reports.Modules` namespace. Custom covers everything else. Origin grants no trust or privileges.

The permission table shows scope, effect, traits, winning rule kind and effective resource mode. `GetPermissionsAsync()` requires the sensitive grant and returns the compiled `IPermissionCatalog.Policies` snapshot. To check a particular caller, use the [permission authorizer](../../monica-infra-web/references/access-control.md).

Full diagnostics support these operations.

- Refresh reads the startup composition snapshot and `ModuleDiagnosticsFacade.GetResourceActivationsAsync()` without rerunning callbacks or rescanning assemblies.
- Resource activation records show `Manual`/`Disabled` resources by default (toggle `All` for `Automatic`) and describe startup admission only, not runtime readiness.
- Baseline export/import (up to 10 MiB JSON) compares startup timing within the page session without exporting option values, assembly paths, or stack traces.
