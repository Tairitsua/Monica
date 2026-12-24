namespace Monica.EventBus.Services.Support;

/// <summary>
/// The selected receiver was unavailable before dispatch. Transports must leave the input unacknowledged
/// and bypass processing retries, skips and dead-letter handling. Handler failures use the normal retry policy.
/// </summary>
public sealed class EventDeliveryNotAcceptedException(string message) : InvalidOperationException(message);
