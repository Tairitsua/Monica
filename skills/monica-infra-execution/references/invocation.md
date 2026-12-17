# Call a published application contract

Inject the published interface (for example `IContractOrder`) for same-process and cross-host calls. Each method identifies an operation. The generated client routes it using the host's authority policy and role placement.

## Vocabulary and registration

- `AddApplicationInvocation()` composes `AddApplicationModel()`, `AddApplication()` and `AddApiClient()`. Configure [authentication](../../monica-infra-web/references/access-control.md) in the host.
- Configure `AddApiClient().ConfigHttpClientRegisterProvider<TProvider>()` when a contract may require HTTP. Factory handlers are pooled. Read request-specific credentials at send time.
- `AddApplicationEndpoints()` maps HTTP receivers for active local owners. A host used only as a caller does not need receivers.

## Contract and generation ownership

Use `$monica-application-building-blocks` → `references/templates/application-contract.md` for typed callers and `references/templates/operation.md` for implementations. Keep shared interfaces and DTOs in Protocol with `Monica.ApplicationModel` and `Monica.Core`. Include `Monica.Generators` in participating builds. Keep implementations and service dependencies in the owning role.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

[ApplicationContract(ReferenceDomains.Ordering, ReferenceRoles.OrderingReporting)]
public interface IContractOrderReports
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/queries/GetOrderSummary")]
    Task<Result<OrderSummaryDto>> GetOrderSummaryAsync(CancellationToken cancellationToken = default);

    [QueryOperation(Placement = OperationPlacement.ActiveOwner), InternalOperation]
    Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken = default);
}
```

Choose `[QueryOperation]` or `[CommandOperation]` by business intent, independently of HTTP verb and method name. Pin `Id` before a declaration rename when consumers rely on a stable identity. Choose exactly one exposure for each contract method.

| Exposure | Delivery |
| --- | --- |
| `[PublicHttp]` | Local or one declared HTTP path. Auto uses query for GET/DELETE and JSON body otherwise. |
| `[InternalOperation]` | Local or an authenticated JSON POST to `/_monica/internal/v1/{operationId}`. Configure [transport admission](caller-context-and-authority.md#authenticate-the-receiving-transport). |
| `[LocalOnly]` | Local execution only. Include the implementation wherever it is called. |

Use the [HTTP parameter rules](../../monica-infra-web/references/endpoints-and-execution.md#request-binding) for the public path. An internal POST takes zero or one JSON input. Local-only methods have no HTTP binding constraints. A trailing cancellation token is always separate. The generated client builds a URL and selects a body only after placement selects remote dispatch.

For browser-only operations, put `[OperationGroup]` on a role class and declare intent and `[PublicHttp]` on the method. The group prefix applies to its own HTTP methods. Keep form uploads on HTTP-only methods. Do not duplicate a contract's attributes on its implementation.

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
    monica.AddWebApi();
    monica.AddApplicationEndpoints();
});
```

An `[ApplicationHost]` generates clients and a manifest. Inject the contract. The host privately activates implementations through keyed DI. Do not register, inject or create the implementation in business code.

`LocalWhenAvailable` prefers a packaged implementation. `ActiveOwner` also requires an active owning role. Omitted implementations route to the owner over HTTP when allowed. Quarantined operations reject with 503. Each call consults [caller context and authority](caller-context-and-authority.md), including nested calls. A failed remote call never falls back locally.

## Transaction participation

Generated clients default to `ApiTransaction.Shared` (`Monica.ApplicationModel.Models`). `api.WithTransaction(ApiTransaction.Independent)` selects a separate commit boundary; `api.WithTransaction(ApiTransaction.Shared)` explicitly requests participation. Each returns a view without mutating the original client.

- Nested Shared Local calls reuse an active logical unit of work's provider. Otherwise Local execution opens a scope; scope creation by itself does not turn a nested Shared call into a presentation boundary. An Independent Local child owns a separate operation.
- While a physical local transaction is active, a `Shared` call resolving remotely (including via `ActiveOwner` or authority policy) **throws before sending HTTP** and never falls back to `Independent`.
- Returned failures and caught exceptions never automatically mark rollback; use `IExecutionTransaction.Abort(...)` explicitly. See [Shared and independent API calls](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) and [Query contracts](../../monica-infra-persistence/references/transactions.md#query-contracts-and-failure-propagation).

## Manifest, discovery, and telemetry

For an executable host, call `if (OperationManifest.TryExport<Monica.Generated.GeneratedApplicationManifest>(args)) return;` before building the host. Import `Monica.ApplicationCatalog.targets` and set `MonicaExportOperationManifest` to `true` to export `operation-manifest.json` beside the build output. The same host can export through `--operation-manifest`. Schema version 2 records one nullable `httpBinding` and each parameter's `source` (`Route`, `Query`, `QueryObject`, `Body`, `Form`, `Local` or `CancellationToken`). Caller coverage is limited to static contract calls. Regenerate the reviewed baseline with the same schema version after an upgrade. Use `python scripts/check_operation_manifest.py baseline.json candidate.json` with comparable builds of the same host. The checker reports added and removed IDs plus changed ownership, typed signatures, intent, bindings, exposure, placement, authorization and transaction settings. Exit 1 means contract drift and exit 2 means invalid input. Review intended changes before accepting a new baseline. The reference application keeps its reviewed projection in `tests/Test.Monica.Reference.Api/operation-contracts.json`.

Inspect the full manifest for implementation, requirement and static caller changes. Check DTO fields, dynamically resolved calls and external HTTP consumers separately.

- **HTTP limits & discovery:** `IRemoteCallClient` defaults to `CallTimeout = 60 s`, `MaxResponseBodyBytes = 16 MiB`, and adds **no retries**. To resolve logical base URIs via Service Discovery, attach `http.AddMonicaServiceDiscovery()` inside `ConfigHttpClientBuilder(...)`; see `$monica-infra-coordination` → `references/service-discovery.md#outbound-endpoint-discovery`. A timeout or downstream 429 does not establish whether a command executed. See [results](results.md) and [exception diagnostics](exception-diagnostics.md).
- **Telemetry:** meter `Monica.Application.Invocation` emits `monica.invocation.remote.duration` (seconds) with bounded `outcome` and `transport` tags (gRPC is unsupported).
