using System.ComponentModel.DataAnnotations;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Ordering.Domain;

[assembly: ApplicationRole("ordering", "Ordering")]

namespace Ordering.Role;

/// <summary>A nonblank SKU and a positive quantity.</summary>
public sealed record CreateOrder([property: Required] string? Sku, [property: Range(1, int.MaxValue)] int Quantity);

/// <summary>The identifier for querying the accepted order.</summary>
public sealed record OrderCreated(Guid Id);

[BuildingBlockMetadata("Create an order")]
internal sealed class CommandHandlerCreateOrder(OrderStore store) : CommandHandler
{
    [PublicHttp(ApiHttpMethod.Post, "orders")]
    public Task<Result<OrderCreated>> CreateOrderAsync(CreateOrder input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = store.Create(input.Sku!, input.Quantity);
        return Task.FromResult(Result.Created(new OrderCreated(id)));
    }
}
