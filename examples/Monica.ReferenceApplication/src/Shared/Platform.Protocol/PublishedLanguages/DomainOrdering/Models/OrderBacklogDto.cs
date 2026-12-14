namespace Platform.Protocol.PublishedLanguages.DomainOrdering.Models;

/// <summary>Internal reporting snapshot of orders awaiting approval.</summary>
public sealed record OrderBacklogDto(int DraftOrders);
