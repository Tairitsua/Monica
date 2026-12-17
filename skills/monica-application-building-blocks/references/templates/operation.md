# Operation

Put the implementation in the owning role's `Operations/Operation{Subject}.cs`. Use constructor injection for its domain collaborators. A class can implement a shared [application contract](application-contract.md) and add role-local HTTP methods with `[OperationGroup]`.

```csharp
using Domains.Ordering.Interfaces;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Contracts;

[OperationGroup("api/v1/ordering/orders")]
[BuildingBlockMetadata("Orders", Description = "Reads order summaries and approves draft orders.")]
internal sealed class OperationOrders(IRepositoryOrder repository) : IContractOrderSummaries
{
    public async Task<Result<OrderSummary>> GetAsync(long id, CancellationToken cancellationToken)
    {
        var summary = await repository.FindSummaryAsync(id, cancellationToken);
        return summary is null
            ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
            : Result.Success(summary);
    }

    /// <summary>Approves a draft order.</summary>
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "{id}/approve")]
    [BuildingBlockRequirement("$RequirementId$")]
    public async Task<Result> ApproveAsync(long id, CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(id, cancellationToken);
        if (order is null) return Result.Failure("Order was not found.", ResultStatus.NotFound);

        order.Approve();
        return Result.Success();
    }
}
```

The shared method uses its interface's route. The group prefix applies to `ApproveAsync`. Add a `[QueryOperation]` or `[CommandOperation]` and `[PublicHttp]` for each group-only HTTP method. Co-locate an operation-specific input DTO beside the operation.

Load the tracked entity to invoke a state transition. Project read results through the repository. Commands default to automatic transactions when the host registers UnitOfWork. Queries default to transaction mode `None`. Preserve meaningful failures and explicitly abort if staged writes must be rolled back. [Transaction boundaries](../../../monica-infra-persistence/references/transactions.md)

Implementations are activated through generated bindings. Invoke a shared operation through its typed client. Extract reusable business rules into entities or domain services. Select a separate published method when another operation must call the behavior through the execution pipeline.

Use the [result contract](../../../monica-infra-execution/references/results.md) for application outcomes. For uploads, downloads, and streamed query results, see [HTTP request and response contracts](../../../monica-infra-web/references/endpoints-and-execution.md). For page and selected-field composition, see [resource operations](../../../monica-infra-web/references/resource-operations.md).
