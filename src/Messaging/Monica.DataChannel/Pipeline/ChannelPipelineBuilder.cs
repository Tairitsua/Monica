using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Abstractions.Pipeline;
using Monica.DataChannel.Providers.Default;
using Monica.Modules;

namespace Monica.DataChannel.Pipeline;

/// <summary>
/// Builder for data pipelines.
/// Provides a fluent API for creating and configuring data pipelines.
/// Assembles endpoints, middleware, and other components into a complete pipeline.
/// </summary>
public class ChannelPipelineBuilder
{
    internal TypedChannelPlan? TypedPlan { get; private set; }

    internal void Configure(ChannelOptions options)
    {
        var plan = DataChannelRegistrationValidator.Require(options);
        _innerEndpointMetadata = plan.Local;
        InnerCoreType = plan.Local.GetCommunicationCoreType();
        _outerEndpointMetadata = plan.Peer;
        OuterCoreType = plan.Peer.GetCommunicationCoreType();
        TypedPlan = plan;
    }

    internal void ValidateTypedServices(IServiceProvider provider)
    {
        if (TypedPlan is not { } plan || provider.GetService<IServiceProviderIsService>() is not { } registry) return;
        foreach (var direction in new[] { plan.ToLocal, plan.ToPeer }.OfType<ChannelDeliveryPlan>())
            for (var i = 0; i < direction.Steps.Length; i++)
                try { direction.Steps[i].ValidateServices(registry); }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException($"Channel '{Id}', {direction.Direction}, stage {i}: {error.Message}", error);
                }
    }

    private CommunicationOptions? _innerEndpointMetadata;
    private CommunicationOptions? _outerEndpointMetadata;

    /// <summary>
    /// Gets the communication core type used for the inner endpoint.
    /// </summary>
    public Type? InnerCoreType { get; private set; }

    /// <summary>
    /// Gets the communication core type used for the outer endpoint.
    /// </summary>
    public Type? OuterCoreType { get; private set; }

    private readonly List<IPipelineMiddleware> _middlewares = [];

    /// <summary>
    /// Gets the middleware instances that were added directly to the builder.
    /// </summary>
    public IReadOnlyList<IPipelineMiddleware> Middlewares => _middlewares;

    /// <summary>
    /// Stores middleware types that should be resolved from dependency injection at build time.
    /// </summary>
    private readonly List<Type> _diMiddlewares = [];

    /// <summary>
    /// Gets the pipeline registration identifier.
    /// Used to uniquely identify the pipeline.
    /// </summary>
    public string Id { get; private set; } = null!;

    /// <summary>
    /// Gets the pipeline group identifier.
    /// Used to organize related pipelines together.
    /// </summary>
    public string? GroupId { get; private set; }

    /// <summary>
    /// Sets the outer communication endpoint to the default endpoint implementation.
    /// </summary>
    /// <typeparam name="TCore">The outer communication endpoint type, which must inherit from <see cref="DefaultChannelEndpoint"/>.</typeparam>
    /// <returns>The current builder instance.</returns>
    public ChannelPipelineBuilder SetOuterEndpoint<TCore>() where TCore : DefaultChannelEndpoint
    {
        OuterCoreType = typeof(TCore);
        return this;
    }

    /// <summary>
    /// Sets the inner communication endpoint to the default endpoint implementation.
    /// </summary>
    /// <typeparam name="TCore">The inner communication endpoint type, which must inherit from <see cref="DefaultChannelEndpoint"/>.</typeparam>
    /// <returns>The current builder instance.</returns>
    public ChannelPipelineBuilder SetInnerEndpoint<TCore>() where TCore : DefaultChannelEndpoint
    {
        InnerCoreType = typeof(TCore);
        return this;
    }

    /// <summary>
    /// Sets the inner communication endpoint.
    /// When not configured, the builder falls back to the default inner endpoint implementation, which ignores incoming outer messages.
    /// </summary>
    /// <param name="metadata">The communication metadata that describes the endpoint configuration.</param>
    /// <returns>The current builder instance.</returns>
    public ChannelPipelineBuilder SetInnerEndpoint(CommunicationOptions metadata)
    {
        metadata.EnrichOrValidate();
        _innerEndpointMetadata = metadata;
        InnerCoreType = _innerEndpointMetadata.GetCommunicationCoreType();
        return this;
    }

    /// <summary>
    /// Sets the outer communication endpoint.
    /// This endpoint is required before the pipeline can be built.
    /// </summary>
    /// <param name="metadata">The communication metadata that describes the endpoint configuration.</param>
    /// <returns>The current builder instance.</returns>
    public ChannelPipelineBuilder SetOuterEndpoint(CommunicationOptions metadata)
    {
        metadata.EnrichOrValidate();
        _outerEndpointMetadata = metadata;
        OuterCoreType = _outerEndpointMetadata.GetCommunicationCoreType();
        return this;
    }

    /// <summary>
    /// Adds middleware that should be resolved from dependency injection.
    /// </summary>
    /// <typeparam name="TMiddleware">The middleware type, which must implement <see cref="IPipelineMiddleware"/>.</typeparam>
    /// <returns>The current builder instance.</returns>
    public ChannelPipelineBuilder AddPipeMiddleware<TMiddleware>() where TMiddleware : class, IPipelineMiddleware
    {
        _diMiddlewares.Add(typeof(TMiddleware));
        return this;
    }

    /// <summary>
    /// Adds middleware instances directly to the pipeline.
    /// </summary>
    /// <param name="middlewares">The middleware instances to add.</param>
    /// <returns>The current builder instance.</returns>
    public ChannelPipelineBuilder AddPipeMiddleware(params IPipelineMiddleware[] middlewares)
    {
        _middlewares.AddRange(middlewares);
        return this;
    }

    /// <summary>
    /// Finalizes the identity and validates the required endpoints before host materialization.
    /// </summary>
    /// <param name="id">The unique pipeline identifier.</param>
    /// <param name="groupId">An optional pipeline group identifier.</param>
    internal void Prepare(string id, string? groupId)
    {
        if (OuterCoreType is null)
        {
            throw new InvalidOperationException($"Data channel '{id}' must configure an outer endpoint.");
        }

        if (_innerEndpointMetadata == null && InnerCoreType == null)
        {
            SetInnerEndpoint(new DefaultEndpointOptions());
        }

        Id = id;
        GroupId = groupId;
    }

    /// <summary>
    /// Builds the data pipeline.
    /// Creates and connects all endpoints and middleware to produce a complete data pipeline.
    /// Components marked as transient are wrapped in proxies.
    /// </summary>
    /// <param name="provider">The service provider used to resolve dependencies.</param>
    /// <returns>The fully built data pipeline instance.</returns>
    internal async ValueTask<ChannelPipeline> BuildAsync(IServiceProvider provider)
    {
        static bool CanWrite(CommunicationOptions? options) => options is not DefaultEndpointOptions
            && options?.Direction is ConnectionDirection.Output or ConnectionDirection.InputAndOutput;

        var observableManager = provider.GetRequiredService<IObservableInstanceRegistry>();
        var logger = provider.GetRequiredService<ILogger<ChannelPipeline>>();
        var options = provider.GetRequiredService<IOptions<ModuleDataChannelOption>>().Value;
        IPipelineEndpoint? inner = null;
        IPipelineEndpoint? outer = null;
        ChannelPipeline? pipeline = null;
        try
        {
            inner = TransientProxy.CreateEndpointProxy(provider, InnerCoreType!, ChannelSide.Inner, _innerEndpointMetadata);
            outer = TransientProxy.CreateEndpointProxy(provider, OuterCoreType!, ChannelSide.Outer, _outerEndpointMetadata);
            outer.EntranceType = ChannelSide.Outer;
            var middlewares = new List<IPipelineMiddleware>(_middlewares);
            foreach (var type in _diMiddlewares)
                middlewares.Add(TransientProxy.CreateMiddlewareProxy(provider, type));

            pipeline = new ChannelPipeline(inner, outer, Id, observableManager, logger, options.RecentExceptionToKeep, GroupId);
            pipeline.ConfigureOutputs(provider.GetService<Metrics.MessageMetrics>(),
                TypedPlan is { } plan ? plan.ToLocal is { HasReceiver: false } : CanWrite(_innerEndpointMetadata),
                TypedPlan is { } outputPlan ? outputPlan.ToPeer is not null : CanWrite(_outerEndpointMetadata));
            pipeline.SetMiddlewares(middlewares);
            if (TypedPlan is { } typed) pipeline.SetTypedPlan(typed, provider);
            return pipeline;
        }
        catch (Exception original)
        {
            // Constructors can acquire endpoint resources before a complete pipeline exists.
            var failures = new List<Exception> { original };
            if (pipeline is not null)
            {
                try { await pipeline.DisposeAsync(); }
                catch (Exception failure) { failures.Add(failure); }
            }
            else
            {
                foreach (var endpoint in new[] { outer, inner }.OfType<ICommunicationEndpoint>())
                {
                    try { await endpoint.DisposeAsync(); }
                    catch (Exception failure) { failures.Add(failure); }
                }
            }
            if (failures.Count > 1) throw new PipelineRollbackException(failures);
            throw;
        }
    }
}

/// <summary>The host cannot isolate a setup whose provisional endpoint cleanup failed.</summary>
internal sealed class PipelineRollbackException(IEnumerable<Exception> failures) : AggregateException(failures);
