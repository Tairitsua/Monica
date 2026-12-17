using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.Authorization;
using Platform.Protocol.Application;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Contracts;

/// <summary>Declares the order reporting operations.</summary>
[ApplicationContract(ReferenceDomains.Ordering, ReferenceRoles.OrderingReporting)]
[BuildingBlockMetadata("Order reports contract")]
public interface IContractOrderReports
{
    /// <summary>Returns order totals.</summary>
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/queries/GetOrderSummary")]
    Task<Result<OrderSummaryDto>> GetOrderSummaryAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts draft orders on the active reporting role.</summary>
    [QueryOperation(Placement = OperationPlacement.ActiveOwner), InternalOperation]
    [RequirePermission("Ordering.ReadBacklog")]
    Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken = default);
}
