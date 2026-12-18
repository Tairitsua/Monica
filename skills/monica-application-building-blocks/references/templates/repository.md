# Repository and DbContext

## When to use

Give business callers a narrow contract for tracked aggregate loading, staging and materialized reads. Inherit the minimal native `IRepository<TEntity, TKey>` operations; add a method for a meaningful business query, not one wrapper per LINQ operation.

## Placement and naming

In the domain core place `IRepository{Aggregate}` and `Repository{Aggregate}` together in `Repositories/`. Keep the context and EF mapping in `Persistence/`. The catalog recognizes `IRepository<TEntity>` through direct or inherited contracts. Use the paired names for readability. Add a domain interface when callers need it. A [product EF specialization](../model/naming-and-placement.md#product-specialization-boundaries) does not move the concrete pair to shared infrastructure.

## Minimal implementation

Split the following declarations into their owning files. `Order` and its `Lines` navigation are application types. `OrderSummary` is a read model; use the project's existing DTO when available. Replace the [metadata placeholders](../model/metadata-and-requirements.md) with the actual responsibility and any applicable requirement.

```csharp
using Microsoft.EntityFrameworkCore;
using Monica.ApplicationModel.Annotations;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Services;

public sealed record OrderSummary(long Id, string Number);

public interface IRepositoryOrder : IRepository<Order, long>
{
    Task<Order?> FindForApprovalAsync(string number, CancellationToken cancellationToken = default);
    Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default);
}

[BuildingBlockMetadata("$RepositoryTitle$", Description = "$RepositoryDescription$")]
[BuildingBlockRequirement("$ExistingRequirementId$")]
public sealed class RepositoryOrder(OrderingDbContext context)
    : EfRepository<OrderingDbContext, Order, long>(context), IRepositoryOrder
{
    public override IQueryable<Order> ApplyDetails(IQueryable<Order> query)
        => query.Include(order => order.Lines);

    public Task<Order?> FindForApprovalAsync(string number, CancellationToken cancellationToken = default)
        => Details.AsTracking()
            .SingleOrDefaultAsync(order => order.Number == number, cancellationToken);

    public Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default)
        => DbContext.Orders.AsNoTracking().Where(order => order.Id == id)
            .Select(order => new OrderSummary(order.Id, order.Number))
            .SingleOrDefaultAsync(cancellationToken);
}
```

Put this context in `Persistence/OrderingDbContext.cs`. Import `Monica.Core.DependencyInjection.Abstractions` for `ICachedServiceProvider`. Register the context and provider in the owning composition. `AddRepository()` discovers the concrete repository and its domain interface as scoped services sharing that context.

```csharp
public sealed class OrderingDbContext(
    DbContextOptions<OrderingDbContext> options,
    ICachedServiceProvider serviceProvider)
    : RepositoryDbContext<OrderingDbContext>(options, serviceProvider)
{
    public DbSet<Order> Orders => Set<Order>();
}
```

## Common mistakes

- Mutate the tracked instance returned by `FindForApprovalAsync`, not an attached replacement. The operation owns saving and commit. Protect [concurrent writes](../scenarios/aggregate-concurrency.md) separately.
- Keep `IQueryable`, `DbContext`, `IEfEntityStore` and save methods off the business interface. Materialize reads before the scope ends. Role-owned [resource operations](../../../monica-infra-web/references/resource-operations.md) can compose an EF query executor for query windows.
- Reuse `ApplyDetails` for a canonical loading graph; do not load that graph merely to project a summary. See the [connected example](../scenarios/connected-use-case.md) for a smaller aggregate.

## Related infrastructure

| Need | Read |
| --- | --- |
| Context registration, tracked loading and projections | `$monica-infra-persistence` → `references/repositories.md` |
| UnitOfWork and participants | `$monica-infra-persistence` → `references/transactions.md` |
