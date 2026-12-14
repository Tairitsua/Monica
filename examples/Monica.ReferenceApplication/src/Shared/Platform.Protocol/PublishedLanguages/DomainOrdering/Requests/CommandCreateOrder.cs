using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Requests;

/// <summary>
/// Requests creation of a draft order.
/// </summary>
/// <param name="OrderNumber">The unique business-visible order number.</param>
/// <param name="CustomerName">The customer display name.</param>
/// <param name="Total">The positive order total.</param>
[HttpEndpoint(ApiHttpMethod.Post, "commands/CreateOrder")]
public sealed record CommandCreateOrder(
    string OrderNumber,
    string CustomerName,
    decimal Total) : ICommand<OrderDto>;
