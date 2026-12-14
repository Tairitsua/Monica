using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Abstractions;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Requests;

/// <summary>Reads the product overview without requiring the reporting role's runtime resources.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "queries/GetOrderSummary")]
public sealed record QueryGetOrderSummary : IQuery<OrderSummaryDto>;
