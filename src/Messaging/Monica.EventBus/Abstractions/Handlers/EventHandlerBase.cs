using Monica.Core.DependencyInjection.Abstractions;

namespace Monica.EventBus.Abstractions.Handlers;

/// <summary>
/// Identifies a Monica event handler for conventional transient registration.
/// </summary>
/// <remarks>
/// Include the concrete handler in type discovery and enable Monica conventional dependency injection
/// to activate it with its declared constructor dependencies.
/// </remarks>
public abstract class EventHandlerBase : ITransientDependency;
