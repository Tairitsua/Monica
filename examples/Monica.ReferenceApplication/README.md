# Monica reference application

This example contains one Ordering domain, two domain-owned roles, the product UI and one native executable. It uses the same compiled artifact for combined and split placement. Its repository is an in-memory dictionary; it does not demonstrate shared persistence or transactional rollback.

Run from the repository root:

```bash
dotnet run --project examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api --launch-profile Manual
```

`Manual` is the first and default local profile. It sets `Application__AutonomousWork=false` and enables the existing Startup diagnostics option. Open [Ordering](http://localhost:5275/orders) or [Swagger](http://localhost:5275/swagger). Both role APIs remain available, and the reporting job waits for an explicit native run. The `Automatic` profile uses the same application and permits its once-per-minute report:

```bash
dotnet run --project examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api --launch-profile Automatic
```

The default build includes the diagnostic packages. `ReferenceUI:EnableDiagnostics` selects their routes at startup. To publish only the product and omit the Console assemblies and assets, leave that setting off and run

```bash
dotnet publish examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api -c Release -p:IncludeDiagnostics=false
```

The UI injects `IOrderingCommandApi` and `IOrderingQueryApi`. It uses operation scopes, an Ordering layout, native forms, a product color scheme and Monica localization. The overview is at `/overview`. Production hosts configure identity and policies.

## Ownership and composition

```text
src/
  Domains/Ordering/
    Domains.Ordering/                 # Entities, repository, OptionsOrdering
    Roles.Ordering/                   # Commands, collection query, local event handler
    Roles.Ordering.Reporting/         # Summary query, native role registration, backlog job
  Shared/Platform.Protocol/           # Requests, DTOs, events and stable identifiers
  Presentation/Monica.Reference.UI/   # Product layout, pages, forms and localization
  AppHost/Monica.Reference.Api/
    Composition/                     # Host modules, providers and overview endpoint
    Configurations/                  # OptionsReferenceUI
    Program.cs                       # Native host lifecycle
```

Create shared projects only when they contain real shared code. Protocol references `Monica.ApplicationModel`, `Monica.EventBus` and `Monica.Generators`, without the `Monica.Application` execution runtime. The core, roles and host directly reference the capabilities they use. The Ordering approval handler uses the EventBus base and declares its catalog metadata with ApplicationModel. The executable composes the architecture catalog and Web API. This example has no reusable product infrastructure, independent foundation library, shared testing library or migration project to extract. Four allowed Platform responsibilities do not require four empty projects.

Each core/role assembly declares `ApplicationDomain` or `ApplicationRole`. The host's `[assembly: ApplicationHost]` joins typed methods with role-owned receivers. Protocol declares the Ordering API interfaces and generates the clients. The host includes both roles; each role references only its own core and published contracts. The UI references Protocol and Monica.UI.Host. Its draft review drawer opts into Monica.UI.Primitives for local selection and modal behavior. The product controls its own HTML and CSS. See the [file list and copy instructions](../../skills/monica-application-ui/references/feature-development.md#copy-the-ordering-example).

## Verify a standalone copy

From the repository root after a Release solution build, run

```bash
npm ci --prefix eng/ui-smoke --ignore-scripts
(cd eng/ui-smoke && npx --no-install playwright install chromium)
python eng/verify-ui-example.py
```

This check packs the public projects, uses the restored package cache as the third-party source, and creates a temporary Ordering application outside the repository. Its six projects consume only NuGet packages. It changes the presentation namespace, heading and palette, adds a click listener to the picker and verifies the published application in Chromium. The sample requires no running services. No packages are uploaded.

`Program.cs` keeps `AddMonica`, `Build`, `UseMonica`, `MapMonica` and `Run`. Its `Composition/ReferenceApplicationComposition.cs` owns the executable's module/provider choices and is reused by the host tests. Monica selects `Application:AppId`, validates the complete `Deployment:Applications` map and projects the selected `AppName`. The reporting assembly's `RoleRegistration.ConfigureActive` contributes JobScheduler before the module graph closes. No host role-registration table is maintained. Scheduler scope defaults to `Deployment:Scope`; the issued workload owner remains `ordering.reporting` when placement changes.

## Try the embedded assistant locally

In Development, set `AI__ApiKey` in the process environment. Set `AI__BaseUrl` and `AI__Model` to use a different OpenAI-compatible chat endpoint and model. Set `AI__ApiMode=Responses` for the Responses API (default `Chat`). Set `AI__SupportsImage=true` only for a model that accepts images. The sample grants anonymous access to local demonstration data and stores conversation history under the build output. Use it only on a local development host.

```sh
dotnet run --project src/AppHost/Monica.Reference.Api -p:IncludeAssistant=true -p:IncludeDiagnostics=false -- --ReferenceUI:EnableDiagnostics=false
```

Open `/orders`, select an order and ask the assistant to look it up and cite it. Ask it to approve a draft, review the arguments, and refresh the list to verify the result. For full chat and workbench destinations, use `dotnet run --project src/AppHost/Monica.Reference.Api -p:IncludeAssistant=true` with the Manual launch profile. Open `/jobs/executions` and select an execution after the first scheduled run. Choose **Ask assistant** to prepare a question, then expand and return to the ledger. Press `Alt+Shift+A` to collapse the panel and reopen it from the assistant icon beside search. Check that the draft still refers to the same execution. Select **Read Only** next to the model, ask for the status, then follow the citation to the original execution. The example publishes only read-only scheduler tools. The normal build omits the assistant.

To try session approvals, use **Default** on the Orders page with a new local sample order. Review the proposed change and the scope of any grant. Use the same access picker to revoke it. **Full Access** skips confirmation for eligible operations in the current conversation. Reloading the document restores only the saved history.

## Startup and Managed configuration

`OptionsReferenceUI` is Startup configuration under `ReferenceUI`. `EnableDiagnostics` selects Swagger, module diagnostics and configuration diagnostics before service registration. Changing it requires restart; its value never enters the managed store. The Manual and Automatic launch profiles enable it equally in Debug and Release. Without a launch profile, use `--ReferenceUI:EnableDiagnostics=true` when diagnostics are wanted.

`OptionsOrdering` is Managed configuration. Its section remains `Ordering` and its definition key remains `reference.ordering`, preserving the stored identity despite the CLR naming change. `MaximumOrdersReturned` limits collection queries and `BacklogWarningThreshold` controls reporting severity. An Automatic host publishes and seeds missing definitions into the local file store. A Manual host reads existing documents or uses validated, unpersisted appsettings defaults when they are absent; it does not create or publish a store just by starting. Configuration diagnostics explain read-only authority when an Automatic owner has not established the managed publication.

For a private environment input, select `Application:EnvironmentFiles` before `AddMonica`. One file may supply Startup sections, the complete `Deployment:Applications` map and connection data. It must not contain the Managed `Ordering` section. A higher-priority topology replaces the whole map, including names and roles. A listed file must exist; missing roles, unknown roles and an absent current AppId stop startup. The reference needs no external resources, so its ordinary local profile uses the complete topology already in appsettings.

## Combined and split placement

### Run the same query across processes

From the repository root, run the [backlog example](RoleSplit/Program.cs) with the .NET 10 SDK.

```bash
dotnet run --project examples/Monica.ReferenceApplication/RoleSplit -c Release
```

The [Ordering grant handler](src/Domains/Ordering/Roles.Ordering.Reporting/OrderingGrantHandler.cs) maps an authenticated `permission` claim to `Ordering.ReadBacklog`. The worker enters an explicit caller scope for the local query. Only that scope can request its outbound bearer token. The reporting process checks both peer admission and the same named grant. See [application authorization](../../skills/monica-infra-web/references/application-authorization.md) for the host setup.

The [headless host](RoleSplit/OrderingHost.cs) reuses the reference roles, generated query API and permission checks. Each run supplies its own role map, loopback ports and temporary credentials. It leaves the product launch profiles unchanged.

| Call to `GetOrderBacklogAsync` | Expected result |
| --- | --- |
| Combined roles | Two local drafts. |
| Reporting in a separate process | Three drafts. Only Reporting creates the third. |
| Reporting stopped | 503 with no local fallback. |
| Reporting restarted on the same port | Three drafts. The caller keeps its PID. |

The example exits with an error on any mismatch. It also checks the inactive receiver (404), missing or wrong peer credentials (403), and an admitted peer without a business identity (401). The generated client uses the configured Reporting address. The loopback credential is for this demonstration only. Use authenticated service transport and the application's caller policy in a deployment.

### Inspect role activation in the product host

The default topology assigns `ordering` and `ordering.reporting` to `monica-ordering-reference`. To inspect split activation, replace `Deployment:Applications` in appsettings with:

```json
{
  "monica-ordering-reference": { "AppName": "Ordering API", "Roles": ["ordering"] },
  "monica-ordering-reports": { "AppName": "Ordering reports", "Roles": ["ordering.reporting"] }
}
```

Run the ordinary host, then run the same project on another port:

```bash
dotnet run --project examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api --launch-profile Manual -- --Application:AppId=monica-ordering-reports --urls http://localhost:5276
```

Both processes contain the implementations. Placement controls HTTP ingress and autonomous ownership; the ordinary host still serves the UI's `GetOrderSummary` call locally while its reporting role is remote. Only the reporting owner composes that role's scheduler and exposes its summary receiver. In Manual mode its job stays available for explicit execution; Automatic mode permits scheduling. These demo processes have independent dictionaries. A real split requires shared domain stores appropriate for ordinary local calls.

The [query API](src/Shared/Platform.Protocol/Domains/Ordering/IOrderingQueryApi.cs) declares the backlog query with `ActiveOwner` placement. Its [handler](src/Domains/Ordering/Roles.Ordering.Reporting/Queries/QueryHandlerGetOrderBacklog.cs) enforces `Ordering.ReadBacklog`. [Ordering](src/Domains/Ordering/Roles.Ordering/DomainServices/DomainServiceOrderBacklog.cs) calls this API in either placement. In the reverse direction, [Reporting](src/Domains/Ordering/Roles.Ordering.Reporting/Queries/QueryHandlerGetRecentOrders.cs) calls Ordering through that same API. The [summary handler](src/Domains/Ordering/Roles.Ordering.Reporting/Queries/QueryHandlerGetOrderSummary.cs) publishes a public POST route alongside internal RPC. The [local limit](src/Domains/Ordering/Roles.Ordering/Queries/QueryHandlerGetOrderLimit.cs) has no receiver. The [status resource](src/Domains/Ordering/Roles.Ordering/Resources/ResourceOrderStatus.cs) has only public HTTP.

The [two-host tests](../../tests/Test.Monica.Reference.Api/Composition/InternalOperationTests.cs) use in-process HTTP servers to count calls. They check local execution, one remote call after the split, and zero sends when a shared physical transaction prevents crossing the process boundary. For real HTTP routing and peer admission, use the [backlog example](#run-the-same-query-across-processes).

```bash
dotnet test tests/Test.Monica.Reference.Api --filter FullyQualifiedName~InternalOperationTests
```

## APIs and explicit work

Swagger derives role documents from the actual mapped endpoints: `role.ordering` contains the ordinary API and `role.ordering.reporting` the summary query. The native framework document remains separate. The diagnostic switch does not change receiver placement, authorization or execution policy.

```bash
curl --request POST http://localhost:5275/api/v1/Ordering/queries/GetOrders --header 'Content-Type: application/json' --data '{}'
curl --request POST http://localhost:5275/api/v1/Ordering/commands/CreateOrder --header 'Content-Type: application/json' --data '{"orderNumber":"MON-1003","customerName":"Adventure Works","total":1299.90}'
curl --request POST http://localhost:5275/api/v1/Ordering/commands/ApproveOrder --header 'Content-Type: application/json' --data '{"orderId":"REPLACE_WITH_ORDER_ID"}'
```

Generated Local callers use the real operation pipeline. `EventOrderApproved` invokes the real local handler after the dictionary mutation; durable applications use a transactional outbox. The no-op distributed provider keeps this example free of broker prerequisites. Manual mode does not turn explicit API writes into dry runs.

The reporting job uses the native `JobSchedulerFacade.RunRecurringNowAsync` operation, with owner `ordering.reporting` and job key `typeof(WorkerOrderBacklogReport).FullName`. Its execution history records the real backlog result. This example does not add JobScheduler UI; the framework's native UI can expose the same operation when selected by a host. No replacement manual job engine or application debug switch is introduced.

## Verification

`tests/Test.Monica.Reference.Api` uses `MonicaTestApplicationFactory`, the production composition and the host's generated manifest. It verifies the Manual API create/list/approve flow and local event, configuration identity and read-only Startup behavior, and explicit execution of the real backlog job through the native local scheduler. The File provider receives an isolated test directory; business services and the job are not replaced. These tests belong to the root standard runner:

```bash
dotnet test tests/Test.Monica.Reference.Api -c Release
```

Check [readiness](http://localhost:5275/health) and [liveness](http://localhost:5275/alive), or open [Swagger](http://localhost:5275/swagger) with diagnostics enabled. The reference host registers [OpenTelemetry](../../skills/monica-infra-observability/references/opentelemetry-metrics.md) without a metrics exporter. See the [unified application specification](../../skills/monica-application/references/03-unified-architecture.md) for project boundaries and the shared local-development contract.
