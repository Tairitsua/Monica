namespace Monica.DataChannel.Abstractions;

/// <summary>
/// Marker interface for components that use a transient lifetime.
/// Implementing components are resolved again from the <see cref="IServiceProvider"/> for each delivery.
/// A separate scope owns the endpoint instance used for initialization and its matching cleanup.
/// Failed cleanup is retried on that instance before a new lifecycle scope can open.
/// Because instances are recreated and released, preserve shared state explicitly in a host-scoped dependency.
/// </summary>
public interface ITransientChannelComponent
{
}
