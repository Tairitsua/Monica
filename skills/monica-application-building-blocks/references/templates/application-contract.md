# Application contract

Declare a typed method only for a caller in application code, including a same-role caller. In `src/Shared/Platform.Protocol/Domains/{Domain}/` keep at most one `I{Domain}CommandApi` and one `I{Domain}QueryApi`. Each method has one implementation in a role of that domain. Methods on one API may belong to different roles.

Put each interface in its own file. The examples share a namespace and use the product's existing `AppDomains.Ordering` identifier. See the matching [command](operation.md#approve-an-order) and [query](operation.md#read-an-order-summary).

Each operation has its own identity and policy. Two operations with the same input semantics can share a DTO even when one runs on another node or in an independent transaction. Give them separate DTOs when validation, meaning or versioning differs.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;
using Monica.Core.Results;
using Platform.Protocol.Application;

namespace Platform.Protocol.Domains.Ordering;

[ApplicationContract(AppDomains.Ordering, OperationIntent.Command)]
public interface IOrderingCommandApi
{
    /// <summary>Approves one draft order.</summary>
    Task<Result> ApproveOrderAsync(long id, CancellationToken cancellationToken = default);
}

[ApplicationContract(AppDomains.Ordering, OperationIntent.Query)]
public interface IOrderingQueryApi
{
    /// <summary>Reads the summary of one order.</summary>
    Task<Result<OrderSummary>> GetOrderSummaryAsync(long id, CancellationToken cancellationToken = default);
}

public sealed record OrderSummary(long Id, string Number);
```

Use `Task<Result>` or `Task<Result<T>>` and a trailing optional cancellation token. Avoid overloads and transport-specific parameters. Declare an operation-specific input or response alongside its API. Put shared projections in `Models/`.

| Callers | Contract | [Implementation](operation.md) |
| --- | --- | --- |
| Typed, eligible for remote calls | Ordinary API method | Generic handler |
| Typed and public HTTP | Ordinary API method | Generic handler with `[PublicHttp]` |
| In-process only | `[LocalOnly]` on the method | Generic handler with no HTTP route |
| HTTP only | None | Non-generic handler or resource method with `[PublicHttp]` |

For a live role resource use `[Operation(Placement = OperationPlacement.ActiveOwner)]`. When renaming, [preserve published IDs](../../../monica-infra-execution/references/invocation.md#contract-and-generation-ownership). Keep permissions, transactions and public routes on the implementation.

Configure the [application model](../../../monica-infra-hosting/references/application-model.md) and register [invocation](../../../monica-infra-execution/references/invocation.md). Inject the scoped API and check [transaction participation](../../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) for nested calls. See [HTTP binding](../../../monica-infra-web/references/endpoints-and-execution.md#request-binding) for public clients.
