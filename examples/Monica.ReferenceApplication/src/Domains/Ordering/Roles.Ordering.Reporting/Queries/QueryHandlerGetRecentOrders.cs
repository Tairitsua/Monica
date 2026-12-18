using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Models;

namespace Roles.Ordering.Reporting.Queries;

/// <summary>Fetches the ordering role's recent orders for a reporting client.</summary>
internal sealed class QueryHandlerGetRecentOrders(IOrderingQueryApi queries) : QueryHandler
{
    /// <summary>Lists the recent orders included in the report.</summary>
    [PublicHttp(ApiHttpMethod.Get, "api/v1/Ordering/reports/recent-orders")]
    public Task<Result<IReadOnlyList<OrderDto>>> GetRecentOrdersAsync(CancellationToken cancellationToken)
        => queries.GetOrdersAsync(cancellationToken);
}
