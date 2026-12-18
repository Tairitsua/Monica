namespace Monica.EventBus.Abstractions.Handlers;

/// <summary>
/// Common dispatch contract for local, distributed, and batch handlers.
/// </summary>
/// <remarks>Implement a delivery interface to participate in handler discovery.</remarks>
public interface IEventHandler;
