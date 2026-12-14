# Request contracts

## When to use

Define a request for an independently callable use case or a role-local HTTP endpoint. Select exposure before choosing attributes. A private step is not another operation.

| Caller | Declaration | Location and effect |
| --- | --- | --- |
| Internal application callers | `[ApplicationOperation]` | Published request; generated API without a public REST route |
| Application and public HTTP callers | `[HttpEndpoint]` | Published request; generated API and public HTTP mapping |
| HTTP only | `[HttpEndpoint]` | Role-local request outside the published namespace; no generated domain method |
| Enclosing operation only | Neither | Keep a method on the existing owner, not an unpublished command |

## Placement and naming

Use `Command{Purpose}` or `Query{Purpose}` in its same-named file. Publish in `*.PublishedLanguages.Domain{Domain}.Requests` or a descendant such as `Requests.Fulfillment` in the contract assembly. Topics share one domain API. Keep role-local contracts beside their [handler](request-handler.md); sharing a DTO does not publish a request.

## Minimal implementation

These two files are shown together. `OrderSummary` is an application-owned contract DTO, not a tracked entity. Resolve [annotation placeholders](../model/metadata-and-requirements.md) before use.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Abstractions;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Requests.Fulfillment;

/// <summary>Reads an order summary.</summary>
[HttpEndpoint(ApiHttpMethod.Get, "orders/{Id}")]
[BuildingBlockMetadata(
    "Order Summary Query",
    Description = "Requests the current order summary.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed record QueryGetOrder(long Id) : IQuery<OrderSummary>;

/// <summary>Approves a pending order.</summary>
[ApplicationOperation]
[BuildingBlockMetadata(
    "Approve Order Command",
    Description = "Requests approval of a pending order.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed record CommandApproveOrder(long Id) : ICommand;
```

Use `ICommand` for `Result`, and `ICommand<TData>` or `IQuery<TData>` for `Result<TData>`. `IQuery<Page<T>>` returns `Result<Page<T>>`. A custom published response must implement `IRemoteResultEnvelope<TSelf>` and the request must declare matching intent.

## Common mistakes

- Never combine the two declarations. Only `[HttpEndpoint]` supports role-local HTTP outside the published request namespace; `[ApplicationOperation]` there triggers `AC1005`.
- Keep endpoint metadata on the request, not MVC bindings on the handler. Moving across the namespace boundary changes generated API availability; review callers separately from host mapping.
- Use `DateTime` for wall-clock values and `DateTimeOffset` for instants or explicit offsets. Do not compensate for wire formatting in handlers.

## Related infrastructure

| Need | Read |
| --- | --- |
| Publication, generated contracts and admission | `$monica-infra-execution` → `references/invocation.md#contract-and-generation-ownership` |
| Result envelopes | `$monica-infra-execution` → `references/results.md` |
| HTTP mapping and binding | `$monica-infra-web` → `references/endpoints-and-execution.md` |
