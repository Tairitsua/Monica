using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Platform.Protocol.Application;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Requests;

/// <summary>Reads the backlog from the active reporting role without a public HTTP mapping.</summary>
[ApplicationOperation]
[RunOnRole(ReferenceRoles.OrderingReporting)]
public sealed record QueryGetOrderBacklog : IQuery<OrderBacklogDto>;
