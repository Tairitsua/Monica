using Monica.Core.DependencyInjection.Abstractions;

namespace Monica.Application.Abstractions;

/// <summary>
/// Identifies a domain service building block.
/// </summary>
/// <remarks>
/// Derive from this base to declare a domain service. Monica DI conventionally registers concrete domain services
/// as transient services.
/// </remarks>
public abstract class DomainService : ITransientDependency;
