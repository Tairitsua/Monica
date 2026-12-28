namespace Monica.EventBus.Abstractions.Handlers;

/// <summary>
/// Common dispatch contract for single and batch handlers.
/// </summary>
/// <remarks>Implement a delivery interface to participate in handler discovery.</remarks>
public interface IEventHandler;

/// <summary>Handles one notification on the configured event bus, in an independent service scope.</summary>
/// <remarks>Handlers can run again after delivery failure. Use an Inbox for transactional deduplication.</remarks>
public interface IEventHandler<in TEvent> : IEventHandler
{
    /// <summary>Applies the event. Pass the cancellation token to cancellable operations.</summary>
    Task HandleEventAsync(TEvent eventData, CancellationToken cancellationToken);
}
