# Call a published application contract

Use `I{Domain}CommandApi` / `I{Domain}QueryApi` for business calls, even within one role or transaction. Authority and role placement select Local or HTTP delivery.

## Vocabulary and registration

- `Monica.Application` (`Monica.Application.Invocation`) owns API clients (`ApiClient` / `LocalApiClient` / `HttpApiClient`), routing, and delivery adapters (`IApplicationApiInvoker`, `ILocalApiInvoker`). Local means in-process through the application boundary, not loopback HTTP.
- Use `AddApplicationInvocation()` for unified application-model hosts (composes `ModuleApiClient` automatically). Configure `AddApiClient()` explicitly when registering HTTP providers, customizing call limits, or using standalone adapters. Both paths require host [authentication settings](../../monica-infra-web/references/access-control.md).
- `ConfigHttpClientBuilder` contributions accumulate in declaration order; HTTP factory handlers are pooled, so resolve request-scoped state at send time rather than in handler constructors.

## Contract and generation ownership

`AddMediator()` registers discovered request handlers and their closed `IRequestHandler<TRequest,TResponse>` contracts as transients. `AddApplication()` includes this module and registers domain services. Declare dependencies on concrete constructors. Inject `ILogger<TConcrete>` only when logging. Call other operations through the generated domain API. Resolving `IMediator` through `CachedServiceProvider` also triggers `AC1030`. For placement see `$monica-application-building-blocks` → `references/templates/request-handler.md`.

In `*.PublishedLanguages.Domain{Domain}.Requests` or descendants, declare each request once: `[ApplicationOperation]` for internal calls or `[HttpEndpoint]` to also publish HTTP. Both generate the same domain interface shape.

```csharp
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Requests.Fulfillment;

/// <summary>Reads one order.</summary>
[HttpEndpoint(ApiHttpMethod.Get, "orders/{Id}")]
public sealed record QueryGetOrder(Guid Id) : IQuery<OrderDto>;

/// <summary>Reads the reporting backlog for another role.</summary>
[ApplicationOperation]
[RunOnRole(ReferenceRoles.OrderingReporting)]
public sealed record QueryGetOrderBacklog : IQuery<OrderBacklogDto>;
```

Protocol or per-domain contracts need `Monica.ApplicationModel` (with `Monica.Core`) and `Monica.Generators`, not `Monica.Application` or `Monica.Authority`. Subfolders do not split domain APIs. Keep names unique per API and method/route pairs unique case-insensitively. Host/catalog completeness checks include model-only contracts.

- **Naming & intent:** generated methods drop the `Command`/`Query` prefix (`QueryGetOrder` → `GetOrder`). Requests must declare matching intent via `IQuery<T>`/`ICommand<T>` (or custom `IRequest<TResult>` + `IQueryRequest`/`ICommandRequest` implementing `IRemoteResultEnvelope<TSelf>`). Missing or mismatched intent fails generation (`AC1028`).
- **Generation:** Protocol generates interfaces; hosts generate clients, manifests and owned receivers. Reference the analyzer in both; keep handlers and `ApplicationApiGenerationConfig` out of Protocol.
- **Internal:** JSON body `POST _monica/internal/operations/v1/{ContractDomain}/{Kind}/{OperationName}` (e.g. `Ordering/Query/GetOrderBacklog`) ignores namespace depth and `HttpApiContract`. Only remote calls require [transport admission](caller-context-and-authority.md#authenticate-the-receiving-transport).
- **Public:** clients reuse the declared `api/v1/{Domain}/{Route}` mapping. Override the prefix with `[assembly: HttpApiContract("api/v2")]`. `Binding = Auto` selects query for `GET`/`DELETE`, body otherwise.

Outside `PublishedLanguages`, `[HttpEndpoint]` is HTTP-only; use it for Form uploads (prohibited on published requests). Never combine declarations (`AC1031`), place `[ApplicationOperation]` outside a published namespace (`AC1005`), or use the case-insensitive `_monica/internal` prefix publicly (`AC1032`).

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
    monica.AddAutoControllers();
});
```

- **Ownership:** `ApplicationHost` generates complete clients. Only included, active roles expose receivers. Both forms dispatch directly through the mediator.
- **Placement:** included ordinary operations run locally, omitted ones use HTTP. `[RunOnRole("Ordering.Realtime")]` additionally requires that active role for Local execution; otherwise call its owner. Never fall back on remote failure.
- **Quarantine:** local calls and receivers reject with 503 before handler resolution.
- **Authority:** product policy precedes placement; see [caller context and authority](caller-context-and-authority.md).

## Transaction participation

Generated clients default to `ApiTransaction.Shared` (`Monica.ApplicationModel.Models`). `api.WithTransaction(ApiTransaction.Independent)` selects a separate commit boundary; `api.WithTransaction(ApiTransaction.Shared)` explicitly requests participation. Each returns a view without mutating the original client.

- Nested Shared Local calls reuse an active logical unit of work's provider. Otherwise Local execution opens a scope; scope creation by itself does not turn a nested Shared call into a presentation boundary. An Independent Local child owns a separate operation.
- While a physical local transaction is active, a `Shared` call resolving remotely (including via `[RunOnRole]` or authority policy) **throws before sending HTTP** and never falls back to `Independent`.
- Returned failures and caught exceptions never automatically mark rollback; use `IExecutionTransaction.Abort(...)` explicitly. See [Shared and independent API calls](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) and [Query contracts](../../monica-infra-persistence/references/transactions.md#query-contracts-and-failure-propagation).

## Standalone adapters, discovery, and telemetry

Standalone `Http` and `Local` clients implement both published forms. Their `ApiClient` bases receive the [scoped infrastructure cache](../../monica-infra-hosting/references/dependency-injection.md#scoped-infrastructure-cache) by constructor. HTTP needs service credentials for internal calls. `[assembly: WebApiGenerationConfig]` alone never publishes internal receivers.

Hosts without `AddApplicationModel` configure `[assembly: ApplicationApiGenerationConfig(ApiClientTransportKind.Local, ...)]` (plus `[assembly: WebApiGenerationConfig]` when publishing HTTP receivers) and register `AddApiClient().ConfigDomainInfoProvider(provider).UseLocalTransport()` (or `UseHttpTransport()` + `ConfigHttpClientRegisterProvider<TProvider>()`).

- **HTTP limits & discovery:** `IRemoteCallClient` defaults to `CallTimeout = 60 s`, `MaxResponseBodyBytes = 16 MiB`, and adds **no retries**. To resolve logical base URIs via Service Discovery, attach `http.AddMonicaServiceDiscovery()` inside `ConfigHttpClientBuilder(...)`; see `$monica-infra-coordination` → `references/service-discovery.md#outbound-endpoint-discovery`. A timeout or downstream 429 does not establish whether a command executed. See [results](results.md) and [exception diagnostics](exception-diagnostics.md).
- **Telemetry:** meter `Monica.Application.Invocation` emits `monica.invocation.remote.duration` (seconds) with bounded `outcome` and `transport` tags (gRPC is unsupported).
