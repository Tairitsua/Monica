# Application services

Choose a command for state changes or side effects and a query for reads. The shared base `ApplicationService` groups these components. Derive from a concrete kind and use constructor injection. The generator binds methods and registers targets privately. Neither a naming convention nor `[BuildingBlockMetadata]` registers a component.

For the [typed API](application-contract.md), create `Queries/QueryHandlerGetOrderSummary.cs` in the owning role. Use the exact API name, parameter names, order, types, nullability, cancellation and result. The generic argument selects an API. The class implements just this action.

```csharp
using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;

namespace Roles.Ordering.Queries;

[BuildingBlockMetadata("Read order summary")]
internal sealed class QueryHandlerGetOrderSummary(IRepositoryOrder repository) : QueryHandler<IOrderingQueryApi>
{
    /// <summary>Reads a summary by order ID.</summary>
    [PublicHttp(ApiHttpMethod.Get, "api/v1/ordering/orders/{id}")]
    [BuildingBlockRequirement("$RequirementId$")]
    public async Task<Result<OrderSummary>> GetOrderSummaryAsync(long id, CancellationToken cancellationToken)
    {
        var summary = await repository.FindSummaryAsync(id, cancellationToken);
        return summary is null
            ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
            : Result.Success(summary);
    }
}
```

For a standalone HTTP-only action, use a non-generic handler with one public method and a complete `[PublicHttp]` route. See the [approval command](../scenarios/connected-use-case.md#approve-an-order). Keep helpers private.

Use `Resources/ResourceOrder.cs` deriving from `ResourceService` for simple HTTP maintenance of one resource. Mark each public method with exactly one intent attribute (`[QueryOperation]` or `[CommandOperation]`) and its complete `[PublicHttp]` route. Promote a method to its own handler when a typed caller needs it. Preserve the operation ID explicitly on the API if the published identity must stay fixed.

Load the tracked entity to invoke a state transition. Project read results through the repository. Commands default to automatic transactions when the host registers UnitOfWork. Queries default to transaction mode `None`. Preserve meaningful failures and explicitly abort if staged writes must be rolled back. [Transaction boundaries](../../../monica-infra-persistence/references/transactions.md)

Invoke other operations through typed clients. Extract reusable rules into entities or domain services.

See [results](../../../monica-infra-execution/references/results.md), [uploads, downloads and streams](../../../monica-infra-web/references/endpoints-and-execution.md), and [resource queries](../../../monica-infra-web/references/resource-operations.md).
