# Connected Use-Case Example

This illustrative domain-owned role use case connects local HTTP requests, handlers, an entity, a narrow repository, and its EF implementation. An approval command loads the tracked state owner and calls its invariant directly. A query receives a completed read projection. Neither use case needs a DomainService, event, or job for this requirement.

`Order` and the `Ordering` names are examples. Replace `$RequirementId$` with an applicable actual project requirement when available; follow [metadata debt handling](../model/metadata-and-requirements.md) otherwise. Split these sections into the project's normal source files. Place handlers in Roles.Ordering and the entity/repository in Domains.Ordering under the unified layout.

## Local Requests and Handlers

Both handlers inject only `IRepositoryOrder`. Neither writes application logs. A handler that logs adds `ILogger<THandler>` to its own primary constructor.

These role-local `[HttpEndpoint]` requests sit outside `PublishedLanguages`. They do not generate domain client methods. For published operations see the [request template](../templates/request.md). Put the wire declaration in the role assembly's HttpApiContract.cs, reference the declared role assembly from the complete ApplicationHost, the command in `Roles.Ordering/HandlersCommand/CommandHandlerApproveOrder.cs`, and the query in `Roles.Ordering/HandlersQuery/QueryHandlerGetOrder.cs`.

```csharp
using System.Threading;
using System.Threading.Tasks;
using Monica.Core.Results;
using Monica.ApplicationModel.Annotations;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;
using Domains.Ordering.Interfaces;
using Domains.Ordering.Models;

[assembly: HttpApiContract("api/v1", DomainName = "Ordering")]

namespace Domains.Ordering.Application.HandlersCommand
{
    [HttpEndpoint(ApiHttpMethod.Post, "approve", Binding = ApiRequestBinding.Body)]
    [BuildingBlockMetadata("Approve Order Command",
        Description = "Requests approval of an existing order.", Tags = ["ordering", "approval"])]
    [BuildingBlockRequirement("$RequirementId$")]
    public sealed record CommandApproveOrder(long Id) : ICommand;

    [BuildingBlockMetadata("Approve Order",
        Description = "Loads the order and coordinates its approval transition.", Tags = ["ordering", "approval"])]
    [BuildingBlockRequirement("$RequirementId$")]
    public sealed class CommandHandlerApproveOrder(IRepositoryOrder repository)
        : ApplicationRequestHandler<CommandApproveOrder, Result>
    {
        public override async Task<Result> Handle(CommandApproveOrder request, CancellationToken cancellationToken)
        {
            var order = await repository.GetAsync(request.Id, cancellationToken);
            order.Approve();
            return Result.Success();
        }
    }
}

namespace Domains.Ordering.Application.HandlersQuery
{
    [HttpEndpoint(ApiHttpMethod.Get, "summary", Binding = ApiRequestBinding.Query)]
    [BuildingBlockMetadata("Order Summary Query",
        Description = "Requests an order summary without persistence internals.", Tags = ["ordering", "approval"])]
    [BuildingBlockRequirement("$RequirementId$")]
    public sealed record QueryGetOrder(long Id) : IQuery<OrderSummary>;

    [BuildingBlockMetadata("Get Order Summary",
        Description = "Returns a materialized order summary from its owning repository.", Tags = ["ordering", "approval"])]
    [BuildingBlockRequirement("$RequirementId$")]
    public sealed class QueryHandlerGetOrder(IRepositoryOrder repository)
        : ApplicationRequestHandler<QueryGetOrder, Result<OrderSummary>>
    {
        public override async Task<Result<OrderSummary>> Handle(QueryGetOrder request, CancellationToken cancellationToken)
        {
            var summary = await repository.FindSummaryAsync(request.Id, cancellationToken);
            return summary is null
                ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
                : Result.Success<OrderSummary>(summary);
        }
    }
}
```

## Entity

Place the state owner in `Entities/Order.cs`. Approval rejects a repeated transition independently of the caller; the handler does not assign the approval flag.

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

Place the context in `Repository/OrderingDbContext.cs`. Pass `ICachedServiceProvider` directly to the context base for scoped infrastructure. Keep the handlers independent of that cache. The example uses caller-assigned keys. Apply the project's adopted ID policy when creating orders; the command above mutates an existing order.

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

Use the established host modules to register the context with `AddRepositoryDbContext<OrderingDbContext>` and the provider, discover the domain assembly, and expose `IRepositoryOrder` and its implementation against the same scoped context. The command executes through the existing mediator/execution pipeline; that operation owns commit and rollback. A direct `Handle` call alone does not establish transaction semantics.

Use `$monica-application-unit-testing` to verify scoped identity, persisted approval, rejection and rollback, and the materialized read through the real host. No production repository save loop or detached update is involved.
