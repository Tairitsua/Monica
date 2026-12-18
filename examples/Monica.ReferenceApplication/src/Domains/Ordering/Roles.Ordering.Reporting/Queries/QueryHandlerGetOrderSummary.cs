using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Models;

namespace Roles.Ordering.Reporting.Queries;

/// <summary>Get order summary.</summary>
[BuildingBlockMetadata("Get order summary")]
internal sealed class QueryHandlerGetOrderSummary(IRepositoryOrder repository) : QueryHandler<IOrderingQueryApi>
{
    /// <inheritdoc cref="IOrderingQueryApi.GetOrderSummaryAsync"/>
    [PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/queries/GetOrderSummary")]
    public async Task<Result<OrderSummaryDto>> GetOrderSummaryAsync(CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        return Result.Success(new OrderSummaryDto(orders.Count, orders.Count(order => order.CaptureSnapshot().Status == OrderStatus.Draft)));
    }
}
