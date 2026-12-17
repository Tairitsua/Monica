using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.Authorization;
using Platform.Protocol.Application;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Contracts;

/// <summary>Declares the order management operations.</summary>
[ApplicationContract(ReferenceDomains.Ordering, ReferenceRoles.Ordering)]
[BuildingBlockMetadata("Order management contract")]
public interface IContractOrder
{
    /// <summary>Creates a draft order.</summary>
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/commands/CreateOrder")]
    Task<Result<OrderDto>> CreateOrderAsync(InputCreateOrder request, CancellationToken cancellationToken = default);

    /// <summary>Approves a draft and publishes the local event.</summary>
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/commands/ApproveOrder")]
    Task<Result<OrderDto>> ApproveOrderAsync(InputApproveOrder request, CancellationToken cancellationToken = default);

    /// <summary>Lists the most recent orders.</summary>
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/queries/GetOrders")]
    Task<Result<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken = default);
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
