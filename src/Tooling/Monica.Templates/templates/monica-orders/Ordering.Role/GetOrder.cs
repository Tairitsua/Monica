using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Ordering.Domain;

namespace Ordering.Role;

/// <summary>The public order representation.</summary>
public sealed record OrderDetails(Guid Id, string Sku, int Quantity);

[BuildingBlockMetadata("Get an order")]
internal sealed class QueryHandlerGetOrder(OrderStore store) : QueryHandler
{
    [PublicHttp(ApiHttpMethod.Get, "orders/{id:guid}")]
    public Task<Result<OrderDetails>> GetOrderAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(store.Find(id) is { } order
            ? Result.Success(new OrderDetails(order.Id, order.Sku, order.Quantity))
            : Result.Failure<OrderDetails>("Order not found.", ResultStatus.NotFound));
    }
}
