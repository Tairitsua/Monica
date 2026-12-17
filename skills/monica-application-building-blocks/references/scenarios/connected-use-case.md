# Connected Use-Case Example

This example connects two role-owned methods with an entity and a repository. The command loads tracked state and approves it. The query returns a materialized projection.

## Operation group

Put `OperationOrders.cs` in `Roles.Ordering/Operations/`. For typed callers across a role boundary, publish the method through an [application contract](../templates/application-contract.md).

```csharp
using System.Threading;
using System.Threading.Tasks;
using Domains.Ordering.Interfaces;
using Domains.Ordering.Models;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

namespace Roles.Ordering.Operations;

[OperationGroup("api/v1/ordering/orders")]
[BuildingBlockMetadata("Orders", Description = "Approves existing orders and returns their summaries.")]
[BuildingBlockRequirement("$RequirementId$")]
internal sealed class OperationOrders(IRepositoryOrder repository)
{
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "{id}/approve")]
    public async Task<Result> ApproveAsync(long id, CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(id, cancellationToken);
        if (order is null) return Result.Failure("Order was not found.", ResultStatus.NotFound);

        order.Approve();
        return Result.Success();
    }

    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "{id}")]
    public async Task<Result<OrderSummary>> GetAsync(long id, CancellationToken cancellationToken)
    {
        var summary = await repository.FindSummaryAsync(id, cancellationToken);
        return summary is null
            ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
            : Result.Success(summary);
    }
}
```

## Entity

Place the state owner in `Entities/Order.cs`. Approval rejects a repeated transition independently of the caller; the operation invokes the transition.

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

Place the interface in `Interfaces/IRepositoryOrder.cs`, the implementation in `Repository/RepositoryOrder.cs`, and the domain-private read DTO in `Models/OrderSummary.cs`. The pair's exact names satisfy runtime and source repository discovery. Only the implementation sees EF query operators.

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

namespace Domains.Ordering.Models
{
    public sealed record OrderSummary(long Id, string Number, bool IsApproved);
}

namespace Domains.Ordering.Interfaces
{
    public interface IRepositoryOrder : IRepository<Order, long>
    {
        Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default);
    }
}

namespace Domains.Ordering.Repository
{
    [BuildingBlockMetadata("Order Repository",
        Description = "Stages order changes and materializes order summaries.", Tags = ["ordering", "approval"])]
    [BuildingBlockRequirement("$RequirementId$")]
    public sealed class RepositoryOrder(OrderingDbContext context)
        : EfRepository<OrderingDbContext, Order, long>(context), Interfaces.IRepositoryOrder
    {
        public Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default)
            => DbContext.Orders.AsNoTracking().Where(order => order.Id == id)
                .Select(order => new OrderSummary(order.Id, order.Number, order.IsApproved))
                .SingleOrDefaultAsync(cancellationToken);
    }
}
```

## Context

Place the context in `Repository/OrderingDbContext.cs`. Pass `ICachedServiceProvider` directly to the context base for scoped infrastructure. Operation implementations use normal constructor injection. The example uses caller-assigned keys. Apply the project's adopted ID policy when creating orders; the command above mutates an existing order.

```csharp
using Microsoft.EntityFrameworkCore;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Repository.Persistence.Services;
using Domains.Ordering.Entities;

namespace Domains.Ordering.Repository;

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

Use the established host modules to register the context with `AddRepositoryDbContext<OrderingDbContext>` and the provider, discover the domain assembly, and expose `IRepositoryOrder` and its implementation against the same scoped context. Map the application's HTTP operations with `AddApplicationEndpoints()`. Register UnitOfWork for the command's default transaction policy. The execution pipeline owns commit and rollback.

Use `$monica-application-unit-testing` to verify scoped identity, persisted approval, rejection and rollback, and the materialized read through the real host. No production repository save loop or detached update is involved.
