using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Requests;

/// <summary>
/// Requests the one-way transition of a draft order to approved.
/// </summary>
/// <param name="OrderId">The order identifier.</param>
[HttpEndpoint(ApiHttpMethod.Post, "commands/ApproveOrder")]
public sealed record CommandApproveOrder(Guid OrderId) : ICommand<OrderDto>;
