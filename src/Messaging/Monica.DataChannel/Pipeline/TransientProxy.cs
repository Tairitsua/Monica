using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Abstractions.Pipeline;

namespace Monica.DataChannel.Pipeline;

/// <summary>
/// Factory for transient component proxies.
/// Creates proxy wrappers for pipeline components that use a transient lifetime.
/// </summary>
public static class TransientProxy
{
    /// <summary>
    /// Creates an endpoint proxy for components that support a transient lifetime.
    /// </summary>
    /// <param name="serviceProvider">The service provider.</param>
    /// <param name="componentType">The component type.</param>
    /// <param name="entranceType">The endpoint direction.</param>
    /// <param name="metadata">Optional component metadata.</param>
    /// <returns>The endpoint proxy instance.</returns>
    public static IPipelineEndpoint CreateEndpointProxy(IServiceProvider serviceProvider, Type componentType, ChannelSide entranceType, object? metadata = null)
    {
        // Check whether the component requires a transient lifetime.
        if (IsTransientComponent(componentType))
        {
            var serviceScopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
            return new TransientPipeEndpointProxy(serviceScopeFactory, componentType, entranceType, metadata);
        }

        if (metadata != null)
        {
            return (IPipelineEndpoint) ActivatorUtilities.CreateInstance(serviceProvider, componentType, metadata);
        }

        return (IPipelineEndpoint) ActivatorUtilities.CreateInstance(serviceProvider, componentType);

    }

    /// <summary>
    /// Creates a transform middleware proxy for components that support a transient lifetime.
    /// </summary>
    /// <param name="serviceProvider">The service provider.</param>
    /// <param name="componentType">The component type.</param>
    /// <returns>The transform middleware proxy instance.</returns>
    private static IPipelineTransformMiddleware CreateTransformMiddlewareProxy(IServiceProvider serviceProvider, Type componentType)
    {
        if (!IsTransientComponent(componentType))
        {
            return (IPipelineTransformMiddleware) ActivatorUtilities.CreateInstance(serviceProvider, componentType);
        }

        var serviceScopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
        return new TransientPipeTransformMiddlewareProxy(serviceScopeFactory, componentType);
    }

    /// <summary>
    /// Creates an endpoint middleware proxy for components that support a transient lifetime.
    /// </summary>
    /// <param name="serviceProvider">The service provider.</param>
    /// <param name="componentType">The component type.</param>
    /// <returns>The endpoint middleware proxy instance.</returns>
    private static IPipelineEndpointMiddleware CreateEndpointMiddlewareProxy(IServiceProvider serviceProvider, Type componentType)
    {
        if (!IsTransientComponent(componentType))
        {
            return (IPipelineEndpointMiddleware) ActivatorUtilities.CreateInstance(serviceProvider, componentType);
        }

        var serviceScopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
        return new TransientPipeEndpointMiddlewareProxy(serviceScopeFactory, componentType);
    }

    /// <summary>
    /// Creates a middleware instance or returns its proxy.
    /// Middleware that implements <see cref="ITransientChannelComponent"/> is wrapped in a proxy.
    /// All other middleware types are created directly.
    /// </summary>
    /// <param name="serviceProvider">The service provider.</param>
    /// <param name="componentType">The component type.</param>
    /// <returns>The middleware instance or its proxy.</returns>
    public static IPipelineMiddleware CreateMiddlewareProxy(
        IServiceProvider serviceProvider,
        Type componentType)
    {
        if (componentType.IsAssignableTo(typeof(IPipelineTransformMiddleware)))
        {
            return CreateTransformMiddlewareProxy(serviceProvider, componentType);
        }

        if (componentType.IsAssignableTo(typeof(IPipelineEndpointMiddleware)))
        {
            return CreateEndpointMiddlewareProxy(serviceProvider, componentType);
        }

        throw new InvalidOperationException(
            $"Middleware type '{componentType.FullName}' must implement either " +
            $"{nameof(IPipelineTransformMiddleware)} or {nameof(IPipelineEndpointMiddleware)}.");
    }

    /// <summary>
    /// Determines whether the component type requires a transient lifetime.
    /// </summary>
    /// <param name="componentType">The component type.</param>
    /// <returns><see langword="true"/> if the component is transient; otherwise, <see langword="false"/>.</returns>
    public static bool IsTransientComponent(Type componentType)
    {
        return typeof(ITransientChannelComponent).IsAssignableFrom(componentType);
    }
}

/// <summary>
/// Base class for transient component proxies.
/// Provides the shared logic required to create transient component instances.
/// </summary>
internal abstract class TransientComponentProxyBase(
    IServiceScopeFactory serviceScopeFactory,
    Type componentType,
    object? metadata)
{
    internal Type DeclaredComponentType => ComponentType;
    protected readonly IServiceScopeFactory ServiceScopeFactory = serviceScopeFactory;
    protected readonly Type ComponentType = componentType;
    protected readonly object? Metadata = metadata;

    /// <summary>
    /// Creates a component instance of the requested type.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="scopedServiceProvider">The scoped service provider.</param>
    /// <returns>The created instance.</returns>
    protected T CreateInstance<T>(IServiceProvider scopedServiceProvider) where T : class
    {
        var obj = Metadata != null
            ? ActivatorUtilities.CreateInstance(scopedServiceProvider, ComponentType, Metadata)
            : ActivatorUtilities.CreateInstance(scopedServiceProvider, ComponentType);

        if (obj is T typedInstance)
        {
            return typedInstance;
        }

        throw new Exception(
            $"Component type '{ComponentType.FullName}' could not be created as '{typeof(T).FullName}'.");
    }
}

/// <summary>
/// Proxy for transient endpoints.
/// Delegates endpoint calls to transient endpoint instances resolved per operation.
/// </summary>
internal class TransientPipeEndpointProxy(IServiceScopeFactory serviceScopeFactory, Type componentType, ChannelSide entranceType, object? metadata)
    : TransientComponentProxyBase(serviceScopeFactory, componentType, metadata), ICommunicationEndpoint
{
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private AsyncServiceScope? _lifecycleScope;
    private ICommunicationEndpoint? _owner;
    private Exception? _scopeFailure;
    private volatile bool _initialized;

    public ChannelPipeline Pipe { get; set; } = null!;
    public void CollectException(Exception exception, object? source = null, string? description = null, ILogger? logger = null)
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<IPipelineEndpoint>(scope.ServiceProvider);
        instance.Pipe = Pipe;
        instance.EntranceType = EntranceType;
        instance.CollectException(exception, source, description, logger);
    }

    public ChannelSide EntranceType { get; set; } = entranceType;

    public async Task ReceiveDataAsync(ChannelDataContext data)
    {
        await using var scope = ServiceScopeFactory.CreateAsyncScope();
        var instance = CreateInstance<IPipelineEndpoint>(scope.ServiceProvider);
        instance.Pipe = Pipe;
        instance.EntranceType = EntranceType;
        await instance.ReceiveDataAsync(data);
    }

    public dynamic GetMetadata()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<IPipelineEndpoint>(scope.ServiceProvider);
        instance.Pipe = Pipe;
        instance.EntranceType = EntranceType;
        return instance.GetMetadata();
    }

    public async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;
            await ReleaseAsync();
            if (typeof(ICommunicationEndpoint).IsAssignableFrom(ComponentType))
            {
                _lifecycleScope = ServiceScopeFactory.CreateAsyncScope();
                _owner = CreateInstance<ICommunicationEndpoint>(_lifecycleScope.Value.ServiceProvider);
                _owner.Pipe = Pipe;
                _owner.EntranceType = EntranceType;
                await _owner.InitAsync(cancellationToken);
            }
            _initialized = true;
        }
        finally { _lifecycle.Release(); }
    }

    public async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try { await ReleaseAsync(); }
        finally { _lifecycle.Release(); }
    }

    private async Task ReleaseAsync()
    {
        _initialized = false;
        if (_scopeFailure is not null) throw _scopeFailure;
        if (_owner is not null)
        {
            await _owner.DisposeAsync();
            _owner = null;
        }
        if (_lifecycleScope is not { } scope) return;
        try { await scope.DisposeAsync(); }
        catch (Exception failure)
        {
            // DI scopes can report success on a second disposal without retrying the failed service.
            _scopeFailure = new InvalidOperationException(
                $"Failed to release the scope for '{ComponentType.Name}'. Restart the host before reopening the channel.", failure);
            throw _scopeFailure;
        }
        _lifecycleScope = null;
    }

    /// <summary>
    /// Gets the connection direction supported by the communication core.
    /// </summary>
    /// <returns>The supported connection direction.</returns>
    public ConnectionDirection SupportedConnectionDirection()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<ICommunicationEndpoint>(scope.ServiceProvider);
        return instance.SupportedConnectionDirection();
    }

    /// <summary>
    /// Sends data through the proxied communication core.
    /// </summary>
    /// <param name="data">The data context.</param>
    /// <returns>A task that represents the asynchronous send operation.</returns>
    public async Task SendDataAsync(ChannelDataContext data)
    {
        if (!_initialized) throw new InvalidOperationException($"Endpoint '{ComponentType.Name}' is not initialized.");
        await using var scope = ServiceScopeFactory.CreateAsyncScope();
        var instance = CreateInstance<ICommunicationEndpoint>(scope.ServiceProvider);
        instance.Pipe = Pipe;
        instance.EntranceType = EntranceType;
        await instance.SendDataAsync(data);
    }
}

/// <summary>
/// Proxy for transient transform middleware.
/// Resolves a fresh middleware instance for each transform operation.
/// </summary>
internal class TransientPipeTransformMiddlewareProxy(
    IServiceScopeFactory serviceScopeFactory,
    Type componentType)
    : TransientComponentProxyBase(serviceScopeFactory, componentType, null), IPipelineTransformMiddleware
{
    public async Task<ChannelDataContext> PassAsync(ChannelDataContext context)
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<IPipelineTransformMiddleware>(scope.ServiceProvider);
        // Assign the pipeline reference when the middleware requires pipeline access.
        if (instance is IPipelineAware wantAccess && Pipeline != null)
        {
            wantAccess.Pipe = Pipeline;
        }

        return await instance.PassAsync(context);
    }

    public dynamic GetMetadata()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<IPipelineTransformMiddleware>(scope.ServiceProvider);
        if (instance is IPipelineAware pipelineAware && Pipeline is not null)
            pipelineAware.Pipe = Pipeline;
        return instance.GetMetadata();
    }

    public ChannelPipeline? Pipeline { get; set; }
}

/// <summary>
/// Proxy for transient endpoint middleware.
/// Resolves a fresh middleware instance for each operation.
/// </summary>
internal class TransientPipeEndpointMiddlewareProxy(
    IServiceScopeFactory serviceScopeFactory,
    Type componentType)
    : TransientComponentProxyBase(serviceScopeFactory, componentType, null), IPipelineEndpointMiddleware
{
    public dynamic GetMetadata()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<IPipelineEndpointMiddleware>(scope.ServiceProvider);
        instance.Pipe = Pipe;
        return instance.GetMetadata();
    }

    public ChannelPipeline Pipe { get; set; } = null!;
    public void CollectException(Exception exception, object? source = null, string? description = null, ILogger? logger = null)
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var instance = CreateInstance<IPipelineEndpointMiddleware>(scope.ServiceProvider);
        instance.CollectException(exception, source, description, logger);
    }
}
