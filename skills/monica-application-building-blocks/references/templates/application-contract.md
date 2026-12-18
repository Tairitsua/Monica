# Application contract

Declare a typed method only for a caller in application code, including a same-role caller. In `Shared/Platform.Protocol/Domains/{Domain}/` keep at most one `I{Domain}CommandApi` and one `I{Domain}QueryApi`. Each method has one implementation in a role of that domain. Methods on one API may belong to different roles.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;
using Monica.Core.Results;
using Platform.Protocol.Application;

namespace Platform.Protocol.Domains.Ordering;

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

For a live role resource use `[Operation(Placement = OperationPlacement.ActiveOwner)]`. Default IDs use domain, intent and action without the Async suffix. Retain an already published ID with `[Operation(Id = "...")]` on the API method when renaming. Keep permissions, transactions and public routes on the implementation.

Configure the [application model](../../../monica-infra-hosting/references/application-model.md) and register [invocation](../../../monica-infra-execution/references/invocation.md). Inject the scoped proxy. Use `WithTransaction(ApiTransaction.Independent)` only for a deliberate independent commit. See the [HTTP binding rules](../../../monica-infra-web/references/endpoints-and-execution.md#request-binding) for public clients.
