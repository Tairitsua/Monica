using Microsoft.Extensions.DependencyInjection;

namespace Monica.Core.DependencyInjection.Abstractions;

/// <summary>
/// Provides service resolution with per-instance caching.
/// </summary>
/// <remarks>
/// Resolution results are cached by service type and key for the lifetime of the provider instance.
/// Optional and required keyed lookups share a result. For a missing registration, the optional
/// lookup returns <see langword="null"/> and the required lookup throws <see cref="InvalidOperationException"/>.
/// The default scoped registration reuses even transient results within the scope. Inject this provider
/// explicitly into extensible infrastructure that resolves collaborators on demand. Never capture it
/// in a singleton or in work that outlives the scope. Inject loggers directly.
/// </remarks>
public interface ICachedServiceProvider : IKeyedServiceProvider
{
    /// <summary>
    /// Gets the underlying service provider without the per-instance cache layer.
    /// </summary>
    IServiceProvider UnderlyingProvider { get; }
}
