namespace Monica.DataChannel.Providers.TCP;

/// <summary>Most recent failed fan-out. Connection epochs are opaque and valid only for that socket lifetime.</summary>
/// <param name="FailedAt">UTC failure time.</param>
/// <param name="Completed">Connections whose local send completed before the failure.</param>
/// <param name="Failed">Connection on which dispatch stopped. Some bytes may already have been accepted.</param>
/// <param name="Remaining">Number of later targets left unattempted.</param>
public sealed record TcpBroadcastFailure(DateTimeOffset FailedAt, IReadOnlyList<Guid> Completed, Guid Failed, int Remaining);
