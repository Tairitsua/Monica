using Monica.Core.Execution;

namespace Monica.EventBus;

/// <summary>
/// Stable execution points emitted for individual EventBus handler deliveries.
/// </summary>
public static class EventBusExecutionPoints
{
    /// <summary>Processes one event in its own execution scope.</summary>
    public static readonly ExecutionPoint Handler = new("eventbus.handler");

    /// <summary>Represents one atomic batch-handler delivery attempt.</summary>
    public static readonly ExecutionPoint BatchHandler = new("eventbus.batch-handler");
}
