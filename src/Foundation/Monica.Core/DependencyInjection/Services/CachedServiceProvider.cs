using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Core.DependencyInjection.Models.Internal;

namespace Monica.Core.DependencyInjection.Services;

/// <summary>
/// Wraps an underlying service provider and caches resolution results for the lifetime of the wrapper instance.
/// </summary>
public class CachedServiceProvider : ICachedServiceProvider
{
    public IServiceProvider UnderlyingProvider { get; }
    protected ConcurrentDictionary<ServiceIdentifier, Lazy<object?>> CachedServices { get; } = new();

    public CachedServiceProvider(IServiceProvider underlyingProvider)
    {
        UnderlyingProvider = underlyingProvider;
        CachedServices.TryAdd(new ServiceIdentifier(typeof(IServiceProvider)), new Lazy<object?>(underlyingProvider));
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType) =>
        CachedServices.GetOrAdd(new ServiceIdentifier(serviceType),
            static (id, provider) => new Lazy<object?>(() => provider.GetService(id.ServiceType)), UnderlyingProvider).Value;

    /// <inheritdoc />
    public object? GetKeyedService(Type serviceType, object? serviceKey)
    {
        if (UnderlyingProvider is not IKeyedServiceProvider provider)
            throw new InvalidOperationException("This container does not support keyed services.");

        return CachedServices.GetOrAdd(new ServiceIdentifier(serviceKey, serviceType),
            static (id, services) => new Lazy<object?>(() => services.GetKeyedService(id.ServiceType, id.ServiceKey)),
            provider).Value;
    }

    /// <inheritdoc />
    public object GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        GetKeyedService(serviceType, serviceKey)
        ?? throw new InvalidOperationException($"No keyed service for type '{serviceType}' has been registered.");
}
