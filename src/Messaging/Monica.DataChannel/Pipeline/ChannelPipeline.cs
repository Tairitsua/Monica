using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Abstractions.Pipeline;
using Monica.DataChannel.Models;

namespace Monica.DataChannel.Pipeline;

/// <summary>
/// Represents a data pipeline.
/// Acts as the core component of a data channel and is responsible for data transport, transformation, and processing.
/// Manages how endpoints and middleware are connected and coordinated.
/// </summary>
public class ChannelPipeline
{
    private readonly object _initializationGate = new();
    private readonly object _registrationGate = new();
    private readonly Dictionary<string, PipelineComponentRegistration> _componentRegistrations = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    // Null before first use. An empty list means all resources were released, including constructor resources.
    private List<ICommunicationEndpoint>? _ownedEndpoints;
    private bool _acceptingDeliveries;
    private bool _isInitialized;
    private bool _isInitializing;
    private bool _isNotAvailable;
    private string? _initializationError;
    private bool _isDisposed;
    private Task? _disposalTask;
    private static readonly ActivitySource ActivitySource = new(Metrics.DataChannelMetricNames.MeterName);
    private DateTime _updatedAt = DateTime.UtcNow;
    internal ILogger<ChannelPipeline> Logger { get; }
    internal DateTime RegisteredAt { get; } = DateTime.UtcNow;
    internal ChannelProgress Inbound { get; } = new(ChannelFlow.PeerToLocal);
    internal ChannelProgress Outbound { get; } = new(ChannelFlow.LocalToPeer);
    private Metrics.MessageMetrics? _metrics;
    private IServiceProvider? _services;
    internal TypedChannelPlan? TypedPlan { get; private set; }
    private volatile ChannelGeneration? _generation;
    internal ChannelGeneration? CurrentGeneration => _generation;
    internal Guid Generation => _generation?.Id ?? Guid.Empty;
    /// <summary>Whether the channel has closed admission. Source adapters retain unsettled input for redelivery.</summary>
    public bool IsIngressClosed
    {
        get { lock (_initializationGate) return !_acceptingDeliveries || _generation?.Closing == true; }
    }
    /// <summary>Whether providers should emit their typed transport envelopes.</summary>
    public bool UsesTypedMessages => TypedPlan is not null;
    internal void SetTypedPlan(TypedChannelPlan plan, IServiceProvider services) => (TypedPlan, _services) = (plan, services);

    private Func<ChannelOutputTracker>? _createInnerOutput;
    private Func<ChannelOutputTracker>? _createOuterOutput;
    private ChannelOutputTracker? _innerOutput;
    private ChannelOutputTracker? _outerOutput;

    internal void ConfigureOutputs(Metrics.MessageMetrics? metrics, bool inner, bool outer)
    {
        _metrics = metrics;
        ChannelOutputTracker Create() => new(metrics, TimeProvider.System);
        if (inner) _createInnerOutput = Create;
        if (outer) _createOuterOutput = Create;
    }

    internal ChannelOutputStatus? CaptureOutput(PipelineComponentRegistration registration)
    {
        var tracker = registration.Stage switch
        {
            PipelineComponentStage.InnerEndpoint => _innerOutput,
            PipelineComponentStage.OuterEndpoint => _outerOutput,
            _ => null
        };
        return tracker?.Capture((registration.Component as IChannelOutput)?.IsOutputAvailable);
    }

    internal Task DispatchAsync(IPipelineEndpoint destination, ChannelDataContext data)
    {
        var output = destination == OuterEndpoint ? _outerOutput : _innerOutput;
        return output is null ? destination.ReceiveDataAsync(data) : output.DispatchAsync(destination, data);
    }

    /// <summary>Host shutdown token for ordinary deliveries. Typed deliveries follow their generation drain deadline.</summary>
    public CancellationToken HostStopping { get; }

    /// <summary>
    /// Gets or sets the inner endpoint.
    /// Handles data flowing from the outer side into the inner side.
    /// Callers own synchronization of replacement; management captures retire the previous endpoint's action key.
    /// </summary>
    public IPipelineEndpoint InnerEndpoint { get; set; }

    /// <summary>
    /// Gets or sets the outer endpoint.
    /// Handles data flowing from the inner side out to the outer side.
    /// Callers own synchronization of replacement; management captures retire the previous endpoint's action key.
    /// </summary>
    public IPipelineEndpoint OuterEndpoint { get; set; }

    /// <summary>
    /// Gets the unique pipeline identifier.
    /// </summary>
    public string Id { get; }

    /// <summary>Unique registration identifier retained across reconnects and setup restarts.</summary>
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets or sets the pipeline group identifier.
    /// Used to organize related pipelines together.
    /// </summary>
    public string? GroupId { get; set; }

    /// <summary>
    /// Gets whether the last admitted initialization attempt completed successfully. False during an active attempt.
    /// </summary>
    public bool IsInitialized { get { lock (_initializationGate) return _isInitialized; } }

    /// <summary>
    /// Gets a value indicating whether initialization is currently in progress.
    /// </summary>
    public bool IsInitializing { get { lock (_initializationGate) return _isInitializing; } }

    /// <summary>
    /// Gets or sets whether the pipeline is unavailable. Each attempt clears the previous flag before
    /// starting endpoints. A completed initialization preserves any failure reported by a running endpoint.
    /// Reports during cleanup or after shutdown cannot clear the failure of a stopped channel.
    /// </summary>
    public bool IsNotAvailable
    {
        get { lock (_initializationGate) return _isNotAvailable; }
        set
        {
            lock (_initializationGate)
            {
                if (!_acceptingDeliveries || _isNotAvailable == value) return;
                _isNotAvailable = value;
                _updatedAt = DateTime.UtcNow;
            }
        }
    }

    internal ChannelPipeline(IPipelineEndpoint innerEndpoint, IPipelineEndpoint outerEndpoint, string id,
        ILogger<ChannelPipeline> logger, CancellationToken hostStopping, string? groupId)
    {
        Logger = logger;
        HostStopping = hostStopping;
        InnerEndpoint = innerEndpoint;
        OuterEndpoint = outerEndpoint;
        Id = id;
        GroupId = groupId;
        RegisterComponent(innerEndpoint, PipelineComponentStage.InnerEndpoint, 0);
        RegisterComponent(outerEndpoint, PipelineComponentStage.OuterEndpoint, 0);
    }

    /// <summary>
    /// Creates a new data pipeline builder.
    /// </summary>
    /// <returns>A new <see cref="ChannelPipelineBuilder"/> instance.</returns>
    public static ChannelPipelineBuilder Create() => new();

    /// <summary>
    /// Gets the endpoint middleware collection.
    /// These middleware components participate in endpoint-related behavior.
    /// Callers own synchronization of mutations; removed or replaced registration slots retire their action keys.
    /// </summary>
    public List<IPipelineEndpointMiddleware> EndpointMiddlewares { get; private set; } = [];

    /// <summary>
    /// Gets the transform middleware collection.
    /// These middleware components handle data transformation and processing.
    /// Processing order is identical in both message directions. Callers own synchronization of mutations;
    /// removed, replaced or moved registration slots retire their action keys.
    /// </summary>
    public List<IPipelineTransformMiddleware> TransformMiddlewares { get; private set; } = [];

    /// <summary>
    /// Enumerates all middleware registered in the pipeline.
    /// </summary>
    /// <returns>An enumeration of all pipeline middleware.</returns>
    internal IEnumerable<IPipelineMiddleware> GetMiddlewares()
    {
        foreach (var endpointMiddleware in EndpointMiddlewares)
        {
            yield return endpointMiddleware;
        }

        foreach (var transformMiddleware in TransformMiddlewares)
        {
            yield return transformMiddleware;
        }
    }

    /// <summary>
    /// Enumerates all endpoints in the pipeline.
    /// </summary>
    /// <returns>An enumeration of all pipeline endpoints.</returns>
    internal IEnumerable<IPipelineEndpoint> GetEndpoints()
    {
        yield return InnerEndpoint;
        yield return OuterEndpoint;
    }

    /// <summary>
    /// Enumerates all components in the pipeline, including endpoints and middleware.
    /// </summary>
    /// <returns>An enumeration of all pipeline components.</returns>
    internal IEnumerable<IPipelineComponent> GetComponents()
    {
        foreach (var endpoint in GetEndpoints())
        {
            yield return endpoint;
        }

        foreach (var middleware in GetMiddlewares())
        {
            yield return middleware;
        }
    }

    /// <summary>
    /// Assigns middleware to the appropriate internal collections based on type.
    /// </summary>
    /// <param name="middlewares">The middleware collection to assign.</param>
    internal void SetMiddlewares(IReadOnlyList<IPipelineMiddleware> middlewares)
    {
        EndpointMiddlewares = middlewares.OfType<IPipelineEndpointMiddleware>().ToList();
        TransformMiddlewares = middlewares.OfType<IPipelineTransformMiddleware>().ToList();
        for (var ordinal = 0; ordinal < EndpointMiddlewares.Count; ordinal++)
            RegisterComponent(EndpointMiddlewares[ordinal], PipelineComponentStage.EndpointConfiguration, ordinal);
        for (var ordinal = 0; ordinal < TransformMiddlewares.Count; ordinal++)
            RegisterComponent(TransformMiddlewares[ordinal], PipelineComponentStage.Transform, ordinal);
    }

    private void RegisterComponent(IPipelineComponent component, PipelineComponentStage stage, int ordinal)
    {
        var key = Guid.NewGuid().ToString("N");
        _componentRegistrations.Add(key, new(key, stage, ordinal, component));
    }

    internal IReadOnlyList<PipelineComponentRegistration> GetComponentRegistrations()
    {
        lock (_registrationGate)
        {
            ReconcileRegistrations();
            return _componentRegistrations.Values.OrderBy(component => component.Stage)
                .ThenBy(component => component.Ordinal).ToArray();
        }
    }

    internal object? ResolveTypedState(string key)
    {
        var generation = _generation;
        if (generation is null || TypedPlan is not { } plan) return null;
        var parts = key.Split('/');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out var id) || id != generation.Id
            || !int.TryParse(parts[2], out var index)) return null;
        var direction = parts[1] switch
        {
            nameof(ChannelFlow.PeerToLocal) => plan.ToLocal,
            nameof(ChannelFlow.LocalToPeer) => plan.ToPeer,
            _ => null
        };
        if (direction is null || (uint)index >= (uint)direction.MiddlewareCount) return null;
        return GetTypedStageState(generation, direction, index)?.Value;
    }

    private ChannelStageState? GetTypedStageState(ChannelGeneration? generation, ChannelDeliveryPlan direction, int index)
    {
        var state = generation?.GetStage(direction.Direction, index, this);
        var step = direction.Steps[index];
        if (step.ComponentType.IsGenericType && step.ComponentType.GetGenericTypeDefinition() == typeof(Middlewares.MessageDebugger<>)
            && step.Options is Middlewares.CaptureOptions capture)
            state?.GetOrCreate(() => new Middlewares.MessageDebuggerMiddleware(capture.MaxMessages));
        return state;
    }

    internal IEnumerable<PipelineComponentInfo> TypedStages(ChannelGeneration? generation, bool includeDetails)
    {
        if (TypedPlan is not { } plan) yield break;
        foreach (var direction in new[] { plan.ToLocal, plan.ToPeer }.OfType<ChannelDeliveryPlan>())
        {
            for (var i = 0; i < direction.MiddlewareCount; i++)
            {
                var step = direction.Steps[i];
                var state = generation?.FindStage(direction.Direction, i);
                var key = $"{generation?.Id:N}/{direction.Direction}/{i}";
                yield return new PipelineComponentInfo(step, direction.Direction, i, key, state, includeDetails);
            }
        }
    }

    internal IPipelineMiddleware? ResolveMiddleware(string componentKey)
    {
        lock (_registrationGate)
        {
            ReconcileRegistrations();
            return _componentRegistrations.TryGetValue(componentKey, out var registration)
                ? registration.Component as IPipelineMiddleware : null;
        }
    }

    private void ReconcileRegistrations()
    {
        // The gate protects owner-issued keys. Callers still own synchronization of public component mutations.
        var existing = _componentRegistrations.Values.ToDictionary(component => (component.Stage, component.Ordinal));
        _componentRegistrations.Clear();
        RetainOrRegister(InnerEndpoint, PipelineComponentStage.InnerEndpoint, 0);
        RetainOrRegister(OuterEndpoint, PipelineComponentStage.OuterEndpoint, 0);
        var endpoints = EndpointMiddlewares.ToArray();
        for (var ordinal = 0; ordinal < endpoints.Length; ordinal++)
            RetainOrRegister(endpoints[ordinal], PipelineComponentStage.EndpointConfiguration, ordinal);
        var transforms = TransformMiddlewares.ToArray();
        for (var ordinal = 0; ordinal < transforms.Length; ordinal++)
            RetainOrRegister(transforms[ordinal], PipelineComponentStage.Transform, ordinal);

        void RetainOrRegister(IPipelineComponent component, PipelineComponentStage stage, int ordinal)
        {
            if (existing.TryGetValue((stage, ordinal), out var registration) && ReferenceEquals(registration.Component, component))
                _componentRegistrations.Add(registration.Key, registration);
            else RegisterComponent(component, stage, ordinal);
        }
    }

    internal (bool IsInitialized, bool IsInitializing, bool IsNotAvailable, string? Error, DateTime UpdatedAt) CaptureInitializationState()
    {
        lock (_initializationGate) return (_isInitialized, _isInitializing, _isNotAvailable, _initializationError, _updatedAt);
    }

    /// <summary>
    /// Sends data through the pipeline.
    /// The data is processed by transform middleware and then dispatched to the opposite endpoint based on its source side.
    /// Caller cancellation follows the entire delivery, including replacement contexts. Host shutdown cancels ordinary deliveries. Typed generations drain before cancellation.
    /// </summary>
    /// <param name="data">The data context to send.</param>
    /// <returns>A task that represents the asynchronous send operation.</returns>
    public async Task SendDataAsync(ChannelDataContext data)
    {
        var cancellationToken = data.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        ChannelGeneration? generation;
        lock (_initializationGate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (!_acceptingDeliveries)
                throw new InvalidOperationException($"Data channel '{Id}' is not running. Start its setup explicitly before sending.");
            // A concurrent restart must not move this delivery into the replacement generation.
            generation = _generation;
        }
        if (generation is not null)
        {
            generation.Enter();
            try
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, generation.Cancellation);
                data.CancellationToken = cancellation.Token;
                await generation.Ready.WaitAsync(cancellation.Token);
                await DeliverAsync(data, cancellation.Token);
            }
            finally
            {
                data.CancellationToken = cancellationToken;
                generation.Leave();
            }
            return;
        }
        if (!HostStopping.CanBeCanceled)
        {
            await DeliverAsync(data, cancellationToken);
            return;
        }

        using var linked = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, HostStopping) : null;
        data.CancellationToken = linked?.Token ?? HostStopping;
        try { await DeliverAsync(data, data.CancellationToken); }
        finally { data.CancellationToken = cancellationToken; }
    }

    private async Task DeliverAsync(ChannelDataContext data, CancellationToken cancellationToken)
    {
        var source = data.Source;
        var toLocal = source == ChannelSide.Outer;
        var progress = toLocal ? Inbound : Outbound;
        var direction = toLocal ? nameof(ChannelFlow.PeerToLocal) : nameof(ChannelFlow.LocalToPeer);
        var started = Stopwatch.GetTimestamp();
        using var activity = ActivitySource.StartActivity("channel.deliver");
        activity?.SetTag("channel.id", Id);
        activity?.SetTag("channel.instance.id", InstanceId);
        activity?.SetTag("channel.direction", direction);
        progress.Receive();
        var result = "failed";
        var stage = 0;
        var destination = toLocal ? InnerEndpoint : OuterEndpoint;
        var plan = toLocal ? TypedPlan?.ToLocal : TypedPlan?.ToPeer;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TypedPlan is not null)
            {
                if (plan is null) throw new InvalidOperationException($"Delivery direction from {source} is disabled on '{Id}'.");
                await plan.DeliverAsync(_services!, data, this, destination, cancellationToken);
                if (data.FilterReason is { } reason)
                {
                    activity?.SetTag("channel.filter.reason", reason);
                    progress.Filter();
                    result = "filtered";
                    return;
                }
            }
            else
            {
                foreach (var middleware in TransformMiddlewares)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    data = await middleware.PassAsync(data);
                    data.CancellationToken = cancellationToken;
                    stage++;
                }
                cancellationToken.ThrowIfCancellationRequested();
                destination = data.Source == ChannelSide.Outer ? InnerEndpoint : OuterEndpoint;
                await DispatchAsync(destination, data);
                cancellationToken.ThrowIfCancellationRequested();
            }
            progress.Complete();
            result = "completed";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            progress.Cancel();
            result = "cancelled";
            throw;
        }
        catch (Exception error)
        {
            progress.Fail();
            activity?.SetStatus(ActivityStatusCode.Error);
            if (plan is not null) stage = data.FailureStage;
            var component = plan is not null && (uint)stage < (uint)plan.Steps.Length ? plan.Steps[stage].ComponentType
                : TypedPlan is null && stage < TransformMiddlewares.Count ? DeclaredType(TransformMiddlewares[stage])
                : stage < 0 ? typeof(IServiceProvider) : DeclaredType(destination);
            Logger.LogError(error,
                "Delivery failed on {ChannelId} {ChannelInstanceId}, {Direction}, stage {StageIndex} ({ComponentType}).",
                Id, InstanceId, direction, stage, component.FullName);
            throw;
        }
        finally
        {
            activity?.SetTag("channel.result", result);
            _metrics?.RecordDelivery(source, result, started);
        }
    }

    private static Type DeclaredType(object component) =>
        component is TransientComponentProxyBase proxy ? proxy.DeclaredComponentType : component.GetType();

    /// <summary>
    /// Initializes the pipeline and its components.
    /// Rejects concurrent initialization and serializes the admitted attempt with host shutdown.
    /// Releases the previous generation before starting any new endpoint. Failed or cancelled attempts
    /// roll back their resources. A cleanup failure blocks admission until the same endpoint confirms release.
    /// </summary>
    /// <param name="cancellationToken">Cancels initialization; endpoint rollback does not use the cancelled token.</param>
    /// <returns>A task that represents the initialization operation.</returns>
    internal async Task InitAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_initializationGate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isInitializing)
                throw new InvalidOperationException($"Data channel '{Id}' is already initializing.");
            _isInitializing = true;
            _updatedAt = DateTime.UtcNow;
            _isInitialized = false;
            _acceptingDeliveries = false;
            _initializationError = null;
        }
        var completed = false;
        var lifecycleEntered = false;
        string? initializationError = null;
        try
        {
            await _lifecycleLock.WaitAsync(cancellationToken);
            lifecycleEntered = true;
            lock (_initializationGate)
                ObjectDisposedException.ThrowIf(_isDisposed, this);

            if (_ownedEndpoints is { Count: > 0 }) await ReleaseEndpointsAsync();
            cancellationToken.ThrowIfCancellationRequested();
            _ownedEndpoints = GetEndpoints().OfType<ICommunicationEndpoint>().ToList();
            var initializing = typeof(ChannelPipeline);
            try
            {
                if (TypedPlan is not null) _generation = new ChannelGeneration();
                _innerOutput = _createInnerOutput?.Invoke();
                _outerOutput = _createOuterOutput?.Invoke();
                InnerEndpoint.Pipe = this;
                OuterEndpoint.Pipe = this;
                foreach (var middleware in GetMiddlewares().OfType<IPipelineAware>()) middleware.Pipe = this;
                foreach (var proxy in GetMiddlewares().OfType<TransientPipeTransformMiddlewareProxy>())
                    proxy.Pipeline = this;

                lock (_initializationGate)
                {
                    _isNotAvailable = false;
                    _acceptingDeliveries = true;
                }
                foreach (var endpoint in _ownedEndpoints)
                {
                    initializing = DeclaredType(endpoint);
                    await endpoint.InitAsync(cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                _generation?.Open();
                completed = true;
            }
            catch (Exception failure)
            {
                var cancelled = failure is OperationCanceledException && cancellationToken.IsCancellationRequested;
                if (!cancelled)
                    Logger.LogError(failure, "Failed to initialize {ComponentType} on {ChannelId} {ChannelInstanceId}.",
                        initializing.FullName, Id, InstanceId);
                try { await ReleaseEndpointsAsync(); }
                catch (Exception cleanup)
                {
                    // Release reports the cleanup failure. Preserve caller cancellation if it initiated rollback.
                    if (!cancelled) throw new AggregateException(failure, cleanup);
                }
                throw;
            }
        }
        catch (Exception exception)
        {
            initializationError = exception is OperationCanceledException && cancellationToken.IsCancellationRequested
                ? "Channel initialization was cancelled."
                : $"Channel initialization failed ({exception.GetType().Name}).";
            throw;
        }
        finally
        {
            lock (_initializationGate)
            {
                _isInitialized = completed;
                if (!completed) _isNotAvailable = true;
                _isInitializing = false;
                _updatedAt = DateTime.UtcNow;
                _initializationError ??= initializationError;
            }
            if (lifecycleEntered) _lifecycleLock.Release();
        }
    }

    /// <summary>
    /// Retires the host-owned pipeline after any admitted initialization completes.
    /// Releases every endpoint in reverse order, even when another endpoint fails to stop.
    /// Repeated calls observe the same cleanup completion, including its original failure.
    /// </summary>
    internal Task DisposeAsync()
    {
        lock (_initializationGate)
            return _disposalTask ??= DisposeCoreAsync();
    }

    /// <summary>Stops endpoints without retiring the registration. Cleanup cannot be abandoned.</summary>
    internal async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            lock (_initializationGate)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                _isInitialized = false;
                _isNotAvailable = true;
                _acceptingDeliveries = false;
                _initializationError = null;
            }
            await ReleaseEndpointsAsync();
        }
        finally { _lifecycleLock.Release(); }
    }

    private async Task ReleaseEndpointsAsync()
    {
        lock (_initializationGate) _acceptingDeliveries = false;
        var endpoints = _ownedEndpoints ??= GetEndpoints().OfType<ICommunicationEndpoint>().ToList();
        List<Exception>? failures = null;
        var generation = _generation;
        if (generation is { Closing: false })
        {
            var drained = generation.Close(TypedPlan!.DrainTimeout);
            var flushes = endpoints.OfType<IChannelIngress>()
                .Select(async ingress => await ingress.DrainIngressAsync(generation.Cancellation));
            var settlement = Task.WhenAll(flushes.Append(drained));
            try { await settlement; }
            catch (Exception error)
            {
                var failure = (Exception?)settlement.Exception ?? error;
                Logger.LogError(failure, "Ingress drain failed on {ChannelId} {ChannelInstanceId}.", Id, InstanceId);
                (failures ??= []).Add(failure);
            }
        }
        // Retire ingress first. Retry only failed releases, even if the configured endpoints change.
        for (var i = endpoints.Count - 1; i >= 0; i--)
        {
            try
            {
                await endpoints[i].DisposeAsync();
                endpoints.RemoveAt(i);
            }
            catch (Exception error)
            {
                Logger.LogError(error, "Failed to release {ComponentType} on {ChannelId} {ChannelInstanceId}.",
                    DeclaredType(endpoints[i]).FullName, Id, InstanceId);
                (failures ??= []).Add(error);
            }
        }
        if (endpoints.Count == 0)
        {
            _generation = null;
            generation?.Dispose();
        }
        if (failures is not null)
        {
            var failure = new AggregateException($"Data channel '{Id}' cleanup failed.", failures);
            lock (_initializationGate)
                _initializationError = endpoints.Count == 0
                    ? "Channel ingress drain failed. Reinitialize before resuming delivery."
                    : "Channel cleanup failed. Retry cleanup before reopening. Restart the host if release cannot be confirmed.";
            throw failure;
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            lock (_initializationGate)
            {
                _isDisposed = true;
                _isInitialized = false;
                _isNotAvailable = true;
                _acceptingDeliveries = false;
            }

            await ReleaseEndpointsAsync();
        }
        finally { _lifecycleLock.Release(); }
    }
}
