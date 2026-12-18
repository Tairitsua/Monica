using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.Execution;
using Platform.Protocol.Application;
using Platform.Protocol.Domains.Ordering.Models;

namespace Platform.Protocol.Domains.Ordering;

/// <summary>Declares the order management operations.</summary>
[ApplicationContract(ReferenceDomains.Ordering, OperationIntent.Command)]
[BuildingBlockMetadata("Order commands")]
public interface IOrderingCommandApi
{
    /// <summary>Creates a draft order.</summary>
    Task<Result<OrderDto>> CreateOrderAsync(InputCreateOrder request, CancellationToken cancellationToken = default);

    /// <summary>Approves a draft and publishes the local event.</summary>
    Task<Result<OrderDto>> ApproveOrderAsync(InputApproveOrder request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Requests creation of a draft order.
/// </summary>
/// <param name="OrderNumber">The unique business-visible order number.</param>
/// <param name="CustomerName">The customer display name.</param>
/// <param name="Total">The positive order total.</param>
public sealed record InputCreateOrder(
    string OrderNumber,
    string CustomerName,
    decimal Total);

/// <summary>
/// Requests the one-way transition of a draft order to approved.
/// </summary>
/// <param name="OrderId">The order identifier.</param>
public sealed record InputApproveOrder(Guid OrderId);
