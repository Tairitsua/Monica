using Domains.Ordering.Repositories;
using Microsoft.Extensions.Logging;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Models;

namespace Roles.Ordering.Reporting.Queries;

/// <summary>Get order backlog.</summary>
[BuildingBlockMetadata("Get order backlog")]
internal sealed class QueryHandlerGetOrderBacklog(IRepositoryOrder repository, ILogger<QueryHandlerGetOrderBacklog> logger) : QueryHandler<IOrderingQueryApi>
{
    /// <inheritdoc cref="IOrderingQueryApi.GetOrderBacklogAsync"/>
    [RequirePermission("Ordering.ReadBacklog")]
    public async Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        var drafts = orders.Count(order => order.CaptureSnapshot().Status == OrderStatus.Draft);
        logger.LogInformation("Read the reporting backlog of {DraftOrders} draft orders.", drafts);
        return Result.Success(new OrderBacklogDto(drafts));
    }
}
