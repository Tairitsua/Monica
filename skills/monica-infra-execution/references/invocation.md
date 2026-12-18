# Call a published application contract

Inject the published interface (for example `IOrderingCommandApi`) for same-process and cross-host calls. Generated clients apply the host’s authority policy and role placement.

## Vocabulary and registration

- `AddApplicationInvocation()` composes `AddApplicationModel()`, `AddApplication()` and `AddApiClient()`. Configure [authentication](../../monica-infra-web/references/access-control.md) in the host.
- Configure `AddApiClient().ConfigHttpClientRegisterProvider<TProvider>()` when a contract may require HTTP. Factory handlers are pooled. Read request-specific credentials at send time.
- `AddApplicationEndpoints()` maps HTTP receivers for active local owners. A host used only as a caller does not need receivers.

## Contract and generation ownership

For templates, see `$monica-application-building-blocks` (`application-contract.md`, `operation.md`). Protocol references `Monica.ApplicationModel` and `Monica.Core`. Roles reference Protocol and their own domain. Include `Monica.Generators` in participating projects.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;
using Monica.Core.Results;

[ApplicationContract(ReferenceDomains.Ordering, OperationIntent.Query)]
public interface IOrderingQueryApi
{
    Task<Result<OrderSummaryDto>> GetOrderSummaryAsync(CancellationToken cancellationToken = default);

    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken = default);
}
```

Each domain may publish one command API and one query API. The product catalog requires one matching handler per method.

| Intended delivery | Declaration |
| --- | --- |
| Local or authenticated remote call | API method with an implicit `POST /_monica/internal/v1/{operationId}` [receiver](caller-context-and-authority.md#authenticate-the-receiving-transport) |
| Local and remote plus a public route | Same API method, plus `[PublicHttp]` on the handler method |
| In process only | `[LocalOnly]` on the API method. Include the implementation wherever it is called. |
| Public HTTP only | A non-generic handler or resource method with `[PublicHttp]` |

Internal RPC serializes one named JSON property per declared argument. `GetAsync(7, new Query(), ct)` sends `{"id":7,"query":{}}` for an empty query. The generated client supplies defaults and includes null arguments. A parameterless call has no body. Cancellation travels through invocation control. Public [HTTP parameter rules](../../monica-infra-web/references/endpoints-and-execution.md#request-binding) do not affect RPC.

Handler IDs use `{Domain}.{Intent}.{Action}`. Resource IDs include the resource name before the action. Both omit the Async suffix. Keep published identities stable through renames. Set `[Operation(Id = "...")]` on the API method for typed calls or on the implementation for an HTTP-only handler. Resource methods accept an ID on their intent attribute.

## Application hosts, placement, and authority

Mark domain cores with `[assembly: ApplicationDomain(...)]`, role libraries with `[assembly: ApplicationRole(...)]`, and hosts with `[assembly: ApplicationHost]`, then compose placement:

```csharp
builder.AddMonica(monica =>
{
    monica.ConfigureApplication(options => options.AppId = "ordering-api");
    monica.AddApplicationModel(options => options.Applications = new Dictionary<string, ApplicationPlacement>
    {
        ["ordering-api"] = new() { Roles = ["Ordering"] },
        ["ordering-realtime"] = new() { Roles = ["Ordering.Realtime"] }
    });
    monica.AddApplication();
    monica.AddApplicationInvocation();
    monica.AddApiClient().ConfigHttpClientRegisterProvider<OrderingHttpProvider>();
    monica.AddWebApi(); // Includes application endpoints.
});
```

Protocol generates the scoped proxies. An `[ApplicationHost]` assembles the manifest and registers clients through `AddApplicationInvocation()`. Inject the contract. The host privately activates implementations through keyed DI. Do not register, inject or create the implementation in business code.

`LocalWhenAvailable` prefers a packaged implementation. `ActiveOwner` also requires an active owning role. Omitted implementations route to the owner over HTTP when allowed. Quarantined operations reject with 503. Each call consults [caller context and authority](caller-context-and-authority.md), including nested calls. A failed remote call never falls back locally.

## Transaction participation

Generated clients default to `ApiTransaction.Shared` (`Monica.ApplicationModel.Models`). `api.WithTransaction(ApiTransaction.Independent)` selects a separate commit boundary; `api.WithTransaction(ApiTransaction.Shared)` explicitly requests participation. Each returns a view without mutating the original client.

- Nested Shared Local calls reuse an active logical unit of work's provider. Otherwise Local execution opens a scope; scope creation by itself does not turn a nested Shared call into a presentation boundary. An Independent Local child owns a separate operation.
- While a physical local transaction is active, a `Shared` call resolving remotely (including via `ActiveOwner` or authority policy) **throws before sending HTTP** and never falls back to `Independent`.
- Returned failures and caught exceptions never automatically mark rollback; use `IExecutionTransaction.Abort(...)` explicitly. See [Shared and independent API calls](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) and [Query contracts](../../monica-infra-persistence/references/transactions.md#query-contracts-and-failure-propagation).

## Manifest, discovery, and telemetry

For an executable host, call `if (OperationManifest.TryExport<Monica.Generated.GeneratedApplicationManifest>(args)) return;` before building the host. Import `Monica.ApplicationCatalog.targets` and set `MonicaExportOperationManifest` to `true` to export `operation-manifest.json` beside the build output. The same host can export through `--operation-manifest`. Schema version 3 records independent nullable `publicHttpBinding` and `internalRpcBinding` objects. Each lists argument sources in declaration order, excluding cancellation. RPC uses `RpcArgument`. Caller coverage is limited to static contract calls. Regenerate the reviewed baseline with the same schema version after an upgrade. Use `python scripts/check_operation_manifest.py baseline.json candidate.json` with comparable builds of the same host. The checker reports added and removed IDs plus changed ownership, typed signatures, intent, bindings, exposure, placement, authorization and transaction settings. Exit 1 means contract drift and exit 2 means invalid input. Review intended changes before accepting a new baseline. The reference application keeps its reviewed projection in `tests/Test.Monica.Reference.Api/operation-contracts.json`.

Inspect the full manifest for implementation, requirement and static caller changes. Check DTO fields, dynamically resolved calls and external HTTP consumers separately.

- **HTTP limits & discovery:** `IRemoteCallClient` defaults to `CallTimeout = 60 s`, `MaxResponseBodyBytes = 16 MiB`, and adds **no retries**. To resolve logical base URIs via Service Discovery, attach `http.AddMonicaServiceDiscovery()` inside `ConfigHttpClientBuilder(...)`; see `$monica-infra-coordination` → `references/service-discovery.md#outbound-endpoint-discovery`. A timeout or downstream 429 does not establish whether a command executed. See [results](results.md) and [exception diagnostics](exception-diagnostics.md).
- **Telemetry:** meter `Monica.Application.Invocation` emits `monica.invocation.remote.duration` (seconds) with bounded `outcome` and `transport` tags (gRPC is unsupported).

Monica OpenTelemetry tracing subscribes to the `Monica.Application.Invocation` activity source. Logical operation spans identify the operation, hosting AppId, role and delivery. Outgoing spans measure client time separately from receiver execution. Use `UseExecutionTracing()` to capture each outgoing attempt once inside an ambient diagnostic chain. A caller can replace the returned result without dropping the attempt. Keep detailed chains and SQL in debug output only.
