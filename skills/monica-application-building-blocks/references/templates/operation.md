# Application services

Use one handler per action in the owning role. Match the [domain API](application-contract.md) method name, parameter names and order, types, nullability, cancellation and result. The generator activates handlers privately. `ApplicationService` and the framework handler and resource base classes only identify the kind of service. Declare dependencies on the concrete constructor and call other operations through their API. The examples use the [order repository](../scenarios/connected-use-case.md#repository-and-projection) and replace the corresponding HTTP-only actions.

## Approve an order

In `Commands/CommandHandlerApproveOrder.cs`, load the tracked entity and let it enforce the transition. [Declare and grant the permission](../../../monica-infra-web/references/access-control.md#declare-and-enforce-a-permission) in the host. The implementation enforces it for typed and HTTP callers.

```csharp
using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;

namespace Roles.Ordering.Commands;

[BuildingBlockMetadata("Approve order")]
internal sealed class CommandHandlerApproveOrder(IRepositoryOrder repository) : CommandHandler<IOrderingCommandApi>
{
    [RequirePermission("Orders.Approve")]
    [PublicHttp(ApiHttpMethod.Post, "api/v1/ordering/orders/{id}/approve")]
    [BuildingBlockRequirement("$RequirementId$")]
    public async Task<Result> ApproveOrderAsync(long id, CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(id, cancellationToken);
        if (order is null) return Result.Failure("Order was not found.", ResultStatus.NotFound);
        order.Approve();
        return Result.Success();
    }
}
```

Use the default automatic command and call other local operations through their generated API. The owner commits shared changes. A returned failure permits commit, for example when saving an unsuccessful attempt. For a required step, inject the scoped `IUnitOfWorkManager manager` and use [explicit abort](../../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort) with `result.EnsureSuccess(manager)` from `Monica.Repository.UnitOfWork.Abstractions`. The owner rolls back even if a caller catches the rejection.

Reserve `ExecutionTransactionMode.Inherit` on commands for orchestration that should not open its own unit of work. It still joins an active owner. Keep partial-success batches and retry loops outside the atomic operation.

## Read an order summary

In `Queries/QueryHandlerGetOrderSummary.cs` project the domain read model into the API response.

```csharp
using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;

namespace Roles.Ordering.Queries;

[BuildingBlockMetadata("Read order summary")]
internal sealed class QueryHandlerGetOrderSummary(IRepositoryOrder repository) : QueryHandler<IOrderingQueryApi>
{
    /// <summary>Reads a summary by order ID.</summary>
    [RequirePermission("Orders.View")]
    [PublicHttp(ApiHttpMethod.Get, "api/v1/ordering/orders/{id}")]
    [BuildingBlockRequirement("$RequirementId$")]
    public async Task<Result<OrderSummary>> GetOrderSummaryAsync(long id, CancellationToken cancellationToken)
    {
        var summary = await repository.FindSummaryAsync(id, cancellationToken);
        return summary is null
            ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
            : Result.Success(new OrderSummary(summary.Id, summary.Number));
    }
}
```

## HTTP-only actions

For a standalone HTTP-only action, use a non-generic handler with one public method and a complete `[PublicHttp]` route. See the [approval command](../scenarios/connected-use-case.md#approve-an-order). Keep the request and response beside the handler. Move DTOs into a shared protocol when a typed API needs them. Keep helpers private.

Use `Resources/ResourceOrder.cs` deriving from `ResourceService` for simple HTTP maintenance of one resource. Mark each public method with exactly one intent attribute (`[QueryOperation]` or `[CommandOperation]`) and its complete `[PublicHttp]` route. Promote a method to its own handler when a typed caller needs it. Preserve the operation ID explicitly on the API if the published identity must stay fixed.

See [transaction defaults](../../../monica-infra-persistence/references/transactions.md#ordinary-writes-and-adapter-defaults), [results](../../../monica-infra-execution/references/results.md), [uploads, downloads and streams](../../../monica-infra-web/references/endpoints-and-execution.md), and [resource queries](../../../monica-infra-web/references/resource-operations.md).
