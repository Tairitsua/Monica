using Domains.Ordering.Interfaces;
using Microsoft.Extensions.Logging;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization;
using Monica.Core.Results;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Contracts;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Roles.Ordering.Reporting.Operations;

/// <summary>Implements order reporting for the owning role.</summary>
[BuildingBlockMetadata("Order reports")]
internal sealed class OperationOrderReports(IRepositoryOrder repository, ILogger<OperationOrderReports> logger) : IContractOrderReports
{
    /// <inheritdoc />
    public async Task<Result<OrderSummaryDto>> GetOrderSummaryAsync(CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        return Result.Success(new OrderSummaryDto(orders.Count, orders.Count(order => order.CaptureSnapshot().Status == OrderStatus.Draft)));
    }

    /// <inheritdoc />
    public async Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        var drafts = orders.Count(order => order.CaptureSnapshot().Status == OrderStatus.Draft);
        logger.LogInformation("Read the reporting backlog of {DraftOrders} draft orders.", drafts);
        return Result.Success(new OrderBacklogDto(drafts));
    }
}
