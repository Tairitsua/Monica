using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.Execution;
using Platform.Protocol.Application;
using Platform.Protocol.Domains.Ordering.Models;

namespace Platform.Protocol.Domains.Ordering;

/// <summary>Declares the order reporting operations.</summary>
[ApplicationContract(ReferenceDomains.Ordering, OperationIntent.Query)]
[BuildingBlockMetadata("Order queries")]
public interface IOrderingQueryApi
{
    /// <summary>Lists the most recent orders.</summary>
    Task<Result<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns order totals.</summary>
    Task<Result<OrderSummaryDto>> GetOrderSummaryAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts draft orders on the active reporting role.</summary>
    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads the local order limit without opening a network endpoint.</summary>
    [LocalOnly]
    Task<Result<int>> GetOrderLimitAsync(CancellationToken cancellationToken = default);
}
