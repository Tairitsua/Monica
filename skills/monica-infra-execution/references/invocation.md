# Call a domain API

Inject the scoped domain interface for every typed call, including calls within one role. `AddApplicationInvocation()` includes the application model, execution and API client modules. Configure the HTTP client provider if a call can require remote delivery. Application and client registration use native DI lifetimes. Enable [descriptor inspection](../../monica-infra-hosting/references/dependency-injection.md#diagnostics-and-workbench) separately when needed. A receiver selects [application endpoints](../../monica-infra-web/references/endpoints-and-execution.md) separately.

## Contract and generation ownership

Protocol references `Monica.ApplicationModel` and `Monica.Core`. Roles reference Protocol and their own domain. Include `Monica.Generators` in participating projects. See `$monica-application-building-blocks` → `references/templates/application-contract.md` for the exposure choices and `$monica-application-building-blocks` → `references/templates/operation.md` for implementations.

One domain API per intent can span roles. The product catalog requires one implementation per method. Default IDs use `{Domain}.{Intent}.{Action}`, including the resource name before the action for resources. Omit the Async suffix. To preserve an ID during a rename, set `[Operation(Id = "...")]` on the typed API method or HTTP-only handler method. Resource methods take the ID on their intent attribute.

RPC serializes arguments by name, including defaults and nulls. `GetAsync(7, new Query(), ct)` sends `{"id":7,"query":{}}` for an empty query. A parameterless call has no body. Cancellation travels through invocation control. [Public HTTP binding](../../monica-infra-web/references/endpoints-and-execution.md#request-binding) is independent of RPC.

## Application hosts, placement, and authority

Supply the [complete role map in one provider](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations). Splitting roles can leave packaged calls local. For owner-only resources, use `[Operation(Placement = OperationPlacement.ActiveOwner)]` on the contract method or a [scoped authority](caller-context-and-authority.md#route-through-a-product-authority) for a fixed contract. Keep internal RPC enabled.

Register the caller's named HTTP provider and map the destination AppId to a trusted address.

```csharp
builder.AddMonica(monica =>
{
    monica.AddApplicationInvocation();
    monica.AddApiClient().ConfigHttpClientRegisterProvider<OrderingHttpProvider>();
});
```

The application model registers generated scoped clients and private execution bindings. Invocation supplies the invoker. Never register handlers directly. Factory handlers are pooled. Obtain request-specific credentials at send time and [authenticate the receiving transport](caller-context-and-authority.md#authenticate-the-receiving-transport).

1. Each call, including nested calls, consults [authority](caller-context-and-authority.md).
2. Without a remote decision, `LocalWhenAvailable` prefers a packaged implementation. `ActiveOwner` also requires active ownership. A quarantined local target rejects new calls with 503.
3. Otherwise a remote-capable call uses the internal receiver at the selected destination. `[LocalOnly]` requires an eligible local implementation. A failed remote attempt never falls back locally.

Run `dotnet run --project examples/Monica.ReferenceApplication/RoleSplit -c Release` in a Monica checkout. The query sees two local drafts, three on Reporting, 503 during its outage and three after recovery. The caller stays up. Both processes use loopback and temporary credentials.

## Transaction participation

A local Shared call joins the active owner. Creating a new DI scope cannot opt out. Choose `WithTransaction(ApiTransaction.Independent)` on the client if the child must commit separately. A call from an [after-commit action](../../monica-infra-persistence/references/transactions.md#work-after-a-successful-commit) starts fresh work.

Check [transaction participation](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) before dispatch. A Shared call under a physical transaction fails before sending HTTP. Distinguish this local rejection from [a failed remote response or timeout](results.md#error-and-transport-boundaries).

## Manifest, discovery, and telemetry

Export from an executable host with `OperationManifest.TryExport<Monica.Generated.GeneratedApplicationManifest>(args)` before host creation. Return immediately when it succeeds. Use `--operation-manifest` or import `Monica.ApplicationCatalog.targets` and enable `MonicaExportOperationManifest` for `operation-manifest.json` beside the build output.

Schema 3 records nullable `publicHttpBinding` and `internalRpcBinding` independently. The `transaction.mode` string records the method's effective `Automatic` or `Inherit` policy. The caller selects `Shared` or `Independent` at invocation time. Argument sources follow declaration order, exclude cancellation and use `RpcArgument` for RPC. Compare builds of the same host and schema using `python scripts/check_operation_manifest.py baseline.json candidate.json`. Exit 1 indicates contract drift and 2 invalid input. Review changed IDs, owners, signatures, intent, bindings, exposure, placement, authorization and transactions. See `tests/Test.Monica.Reference.Api/operation-contracts.json`. Inspect the full manifest for implementations, requirements and static callers. Check DTO fields, dynamic calls and external clients separately.

- **HTTP limits & discovery:** `IRemoteCallClient` defaults to `CallTimeout = 60 s`, `MaxResponseBodyBytes = 16 MiB`, and adds **no retries**. To resolve logical base URIs via Service Discovery, attach `http.AddMonicaServiceDiscovery()` inside `ConfigHttpClientBuilder(...)`; see `$monica-infra-coordination` → `references/service-discovery.md#outbound-endpoint-discovery`. A timeout or downstream 429 does not establish whether a command executed. See [results](results.md) and [exception diagnostics](exception-diagnostics.md).
- **Telemetry:** meter `Monica.Application.Invocation` emits `monica.invocation.remote.duration` (seconds) with bounded `outcome` and `transport` tags (gRPC is unsupported).

Monica OpenTelemetry tracing subscribes to the `Monica.Application.Invocation` activity source. Logical operation spans identify the operation, hosting AppId, role and delivery. Outgoing spans measure client time separately from receiver execution. Use `UseExecutionTracing()` to capture each outgoing attempt once inside an ambient diagnostic chain. A caller can replace the returned result without dropping the attempt. Keep detailed chains and SQL in debug output only.
