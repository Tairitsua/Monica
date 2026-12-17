# Application contract

Declare the methods that another role or domain can call in `PublishedLanguages/Domain{Domain}/Contracts/IContract{Subject}.cs`. Mark the interface with `[ApplicationContract(domainId, roleId)]`. The role owns the implementation. The contract owns the input, result, operation identity, intent and exposure.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Application;

[ApplicationContract(AppDomains.Ordering, AppRoles.Ordering)]
[BuildingBlockMetadata("Order summaries")]
public interface IContractOrderSummaries
{
    /// <summary>Returns the summary of one order.</summary>
    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "api/v1/ordering/orders/{id}")]
    Task<Result<OrderSummary>> GetAsync(long id, CancellationToken cancellationToken = default);
}

public sealed record OrderSummary(long Id, string Number);
```

| Callers | Choose |
| --- | --- |
| Typed application callers, including a remote host | `[InternalOperation]` adds a service-authenticated receiver |
| Typed callers and public HTTP clients | One `[PublicHttp]` binding |
| Typed callers in this process | `[LocalOnly]` requires a local implementation |
| Public HTTP clients for a role-local feature | A method on an [operation group](operation.md) |

Use `[CommandOperation]` for writes and `[QueryOperation]` for reads. One exposure per method is required. Declare a separate simple parameter for each route key and put optional cancellation last. Choose one expanded DTO or individual simple parameters for query values. JSON operations accept at most one body input. Omit empty requests. Follow the [HTTP binding rules](../../../monica-infra-web/references/endpoints-and-execution.md#request-binding). Return `Task<Result>` or `Task<Result<T>>`. Keep input records and response DTOs focused on data. Do not expose HTTP files, streams or infrastructure services through a shared interface.

The default operation ID uses the domain, interface and method names. Set `Id` on the intent attribute when you need to preserve an existing identity through a rename. Select `OperationPlacement.ActiveOwner` for a method requiring the role's active resources. Set business authorization on the declaration or implementation method. The operation pipeline uses the attributes from both.

Configure the [application model](../../../monica-infra-hosting/references/application-model.md) and register [invocation](../../../monica-infra-execution/references/invocation.md) in the host. Resolve the interface to call the generated scoped proxy. Use `WithTransaction(ApiTransaction.Independent)` on that client for an explicit independent invocation.
