namespace Platform.Protocol.Domains.Ordering.Models;

/// <summary>Internal reporting snapshot of orders awaiting approval.</summary>
public sealed record OrderBacklogDto(int DraftOrders);
