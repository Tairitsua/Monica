using Domains.Ordering.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Requests;

namespace Roles.Ordering.Reporting.HandlersQuery;

/// <summary>Counts draft orders for authorized internal callers on the reporting owner.</summary>
[BuildingBlockMetadata("Read order backlog")]
[Authorize(Policy = "ReadOrderBacklog")]
public sealed class QueryHandlerGetOrderBacklog(
    IRepositoryOrder repository,
    ILogger<QueryHandlerGetOrderBacklog> logger)
    : ApplicationRequestHandler<QueryGetOrderBacklog, Result<OrderBacklogDto>>
{
    /// <inheritdoc />
    public override async Task<Result<OrderBacklogDto>> Handle(QueryGetOrderBacklog request, CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        var drafts = orders.Count(order => order.CaptureSnapshot().Status == OrderStatus.Draft);
        logger.LogInformation("Read the reporting backlog of {DraftOrders} draft orders.", drafts);
        return Result.Success(new OrderBacklogDto(drafts));
    }
}
