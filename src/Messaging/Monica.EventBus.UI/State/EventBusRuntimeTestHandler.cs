using Monica.Core.Modularity.Annotations;
using Monica.EventBus.Abstractions.Handlers;

namespace Monica.EventBus.UI.State;

/// <summary>
/// Runtime event handler used by EventBus UI test listeners.
/// </summary>
/// <typeparam name="TEvent">Event payload type captured by the listener.</typeparam>
[ExcludeFromBusinessTypeDiscovery]
internal sealed class EventBusRuntimeTestHandler<TEvent>(Func<object, Task> onEvent) : IEventHandler<TEvent>
{
    private readonly Func<object, Task> _onEvent = onEvent;

    /// <summary>
    /// Captures a delivered event payload.
    /// </summary>
    /// <param name="eventData">Event payload.</param>
    /// <param name="cancellationToken">Signals that the publisher is no longer waiting.</param>
    public Task HandleEventAsync(TEvent eventData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _onEvent(eventData!);
    }
}
