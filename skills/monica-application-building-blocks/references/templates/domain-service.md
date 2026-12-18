# Domain services

## When to use

Use a `DomainService` for a rule with no single entity owner, or for a named business operation that coordinates entities, repositories, and other domain services within one bounded context. A single command, event handler, or job can be its only caller. The service may perform the whole business sequence, choose the order of its steps, apply business rejection rules, and return the outcome to the caller. Each entity still protects its own invariants.

The entry point and execution pipeline own dispatch, scope, transaction participation, and retry policy. When a retry requires fresh tracked state, obtain the domain service inside the new attempt's scope and use that instance for the business sequence. The handler can then map its outcome to the public response. A simple handler that loads an order and calls `order.Approve()` needs no additional service.

## Placement and naming

Place `DomainService{Purpose}.cs` under the owning core's `DomainServices/`, for example `Domains.Ordering/DomainServices/DomainServiceApproveOrder.cs`. Derive from `Monica.Application.Abstractions.DomainService` for transient registration by `AddApplication()`. Use the core for `$DomainNamespace$` and the business operation for `$FeatureName$`.

## Minimal implementation

`Order`, `Warehouse`, and their repositories are application-owned example types. One approval command checks warehouse capacity, reserves stock, and approves the order in the caller's transaction. The warehouse rejects a reservation when stock is insufficient. The order owns its approval transition. The handler can return the approved order's identifier after the operation succeeds.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Application.Abstractions;

namespace $DomainNamespace$.DomainServices;

[BuildingBlockMetadata(
    "$FeatureName$ Domain Rules",
    Description = "Coordinates stock reservation and order approval.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class DomainService$FeatureName$(
    IRepositoryOrder orders,
    IRepositoryWarehouse warehouses) : DomainService
{
    public async Task<Order> ExecuteAsync(
        long orderId,
        long warehouseId,
        CancellationToken cancellationToken = default)
    {
        var order = await orders.GetAsync(orderId, cancellationToken);
        var warehouse = await warehouses.GetAsync(warehouseId, cancellationToken);
        warehouse.ReserveStock(order);
        order.Approve();
        return order;
    }
}
```

## Common mistakes

- Keep individual transitions on the [entity](entity.md). A service that only forwards a repository projection or loads one object and invokes one method usually adds no boundary.
- Inject the narrow repositories the service uses. Add `ILogger<TService>` to the primary constructor only when the service logs. Do not resolve collaborators from a service locator.
- Use ordinary returns and exceptions. Leave public result translation to the [operation](operation.md), and keep transport, UI and retry orchestration out of the service.

## Related infrastructure

| Need | Read |
| --- | --- |
| Module registration and lifetime | `$monica-infra-hosting` → `references/dependency-injection.md` |
| Scoped state and transactions | `$monica-infra-persistence` → `references/transactions.md` |
