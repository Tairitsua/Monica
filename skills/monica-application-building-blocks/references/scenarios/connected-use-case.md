# Connected Use-Case Example

This example connects two role-owned methods with an entity and a repository. The command loads tracked state and approves it. The query returns a materialized projection.

## Approve an order

Put `CommandHandlerApproveOrder.cs` in `Roles.Ordering/Commands/`. This HTTP-only command declares the complete route on its implementation. When business code needs to call the operation, declare it on the domain's [application contract](../templates/application-contract.md) and derive the handler from `CommandHandler<IOrderingCommandApi>`.

```csharp
using System.Threading;
using System.Threading.Tasks;
using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

namespace Roles.Ordering.Commands;

[BuildingBlockMetadata("Approve order", Description = "Approves an existing order.")]
[BuildingBlockRequirement("$RequirementId$")]
internal sealed class CommandHandlerApproveOrder(IRepositoryOrder repository) : CommandHandler
{
    [PublicHttp(ApiHttpMethod.Post, "api/v1/ordering/orders/{id}/approve")]
    public async Task<Result> ApproveOrderAsync(long id, CancellationToken cancellationToken = default)
    {
        var order = await repository.FindAsync(id, cancellationToken);
        if (order is null) return Result.Failure("Order was not found.", ResultStatus.NotFound);

        order.Approve();
        return Result.Success();
    }
}
```

## Read the summary

Put `QueryHandlerGetOrder.cs` in `Roles.Ordering/Queries/`. It reads the projection directly without loading the tracked aggregate.

```csharp
using System.Threading;
using System.Threading.Tasks;
using Domains.Ordering.Models;
using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

namespace Roles.Ordering.Queries;

[BuildingBlockMetadata("Get order", Description = "Reads one order summary.")]
[BuildingBlockRequirement("$RequirementId$")]
internal sealed class QueryHandlerGetOrder(IRepositoryOrder repository) : QueryHandler
{
    [PublicHttp(ApiHttpMethod.Get, "api/v1/ordering/orders/{id}")]
    public async Task<Result<OrderSummary>> GetOrderAsync(long id, CancellationToken cancellationToken = default)
    {
        var summary = await repository.FindSummaryAsync(id, cancellationToken);
        return summary is null
            ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
            : Result.Success(summary);
    }
}
```

## Entity

Place the state owner in `Entities/Order.cs`. The entity rejects a repeated approval for every caller.

```csharp
using System;
using Monica.ApplicationModel.Annotations;
using Monica.Repository.Entity.Abstractions;

namespace Domains.Ordering.Entities;

[BuildingBlockMetadata("Order", Description = "Owns order naming and approval invariants.",
    Tags = ["ordering", "approval"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class Order : Entity<long>
{
    public string Number { get; private set; }
    public bool IsApproved { get; private set; }

    public Order(long id, string number)
    {
        if (string.IsNullOrWhiteSpace(number))
        {
            throw new ArgumentException("Order number is required.", nameof(number));
        }

        Id = id;
        Number = number.Trim();
    }

    public void Approve()
    {
        if (IsApproved)
        {
            throw new InvalidOperationException("Order is already approved.");
        }

        IsApproved = true;
    }
}
```

## Repository and Projection

Place `IRepositoryOrder.cs` and `RepositoryOrder.cs` together in `Repositories/`. Keep the domain-private read DTO in `Models/OrderSummary.cs`. The pair's exact names satisfy runtime and source repository discovery. Only the implementation sees EF query operators.

```csharp
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Monica.ApplicationModel.Annotations;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Services;
using Domains.Ordering.Entities;
using Domains.Ordering.Models;
using Domains.Ordering.Persistence;

namespace Domains.Ordering.Models
{
    public sealed record OrderSummary(long Id, string Number, bool IsApproved);
}

namespace Domains.Ordering.Repositories
{
    public interface IRepositoryOrder : IRepository<Order, long>
    {
        Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default);
    }

    [BuildingBlockMetadata("Order Repository",
        Description = "Stages order changes and materializes order summaries.", Tags = ["ordering", "approval"])]
    [BuildingBlockRequirement("$RequirementId$")]
    public sealed class RepositoryOrder(OrderingDbContext context)
        : EfRepository<OrderingDbContext, Order, long>(context), IRepositoryOrder
    {
        public Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default)
            => DbContext.Orders.AsNoTracking().Where(order => order.Id == id)
                .Select(order => new OrderSummary(order.Id, order.Number, order.IsApproved))
                .SingleOrDefaultAsync(cancellationToken);
    }
}
```

## Context

Place the context in `Persistence/OrderingDbContext.cs`. Pass `ICachedServiceProvider` directly to the context base for scoped infrastructure. Both handlers receive the repository through constructor injection. The example uses caller-assigned keys. Apply the project's adopted ID policy when creating orders. The command above mutates an existing order.

```csharp
using Microsoft.EntityFrameworkCore;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Repository.Persistence.Services;
using Domains.Ordering.Entities;

namespace Domains.Ordering.Persistence;

public sealed class OrderingDbContext(
    DbContextOptions<OrderingDbContext> options,
    ICachedServiceProvider serviceProvider)
    : RepositoryDbContext<OrderingDbContext>(options, serviceProvider)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().Property(order => order.Id).ValueGeneratedNever();
    }
}
```

## Composition and Verification

Use the established host modules to register the context with `AddRepositoryDbContext<OrderingDbContext>` and the provider, discover the domain assembly, and expose `IRepositoryOrder` and its implementation against the same scoped context. Register `AddApplicationInvocation()` and expose the active role's HTTP operations with `AddApplicationEndpoints()`. Register UnitOfWork for the command's default transaction policy. The execution pipeline owns commit and rollback.

Use `$monica-application-unit-testing` to verify scoped identity, persisted approval, rejection and rollback, and the materialized read through the real host. No production repository save loop or detached update is involved.
