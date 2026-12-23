using Microsoft.Extensions.Logging;
using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Core.ObservableInstance.Models;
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
public class ChannelPipeline : IObservableInstance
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
    private IRoleHealthStateProvider? _roleHealth;
    private string? _roleId;
    private RoleWorkAdmission? _admission;
    private CancellationToken _hostStopping;
    private IServiceProvider? _services;
    internal TypedChannelPlan? TypedPlan { get; private set; }
    private volatile ChannelGeneration? _generation;
    internal ChannelGeneration? CurrentGeneration => _generation;
    internal Guid Generation => _generation?.Id ?? Guid.Empty;
    /// <summary>Whether a typed channel is draining. Source adapters retain ownership until admitted work is settled.</summary>
    public bool IsIngressClosed => _generation?.Closing == true;
    /// <summary>Whether providers should emit their typed transport envelopes.</summary>
    public bool UsesTypedMessages => TypedPlan is not null;
    internal void SetTypedPlan(TypedChannelPlan plan, IServiceProvider services) => (TypedPlan, _services) = (plan, services);

    private Func<ChannelOutputTracker>? _createInnerOutput;
    private Func<ChannelOutputTracker>? _createOuterOutput;
    private ChannelOutputTracker? _innerOutput;
    private ChannelOutputTracker? _outerOutput;

    internal void ConfigureOutputs(Metrics.MessageMetrics? metrics, bool inner, bool outer)
    {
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

    internal void BindRole(string roleId, IRoleHealthStateProvider health, CancellationToken hostStopping) =>
        (_roleId, _roleHealth, _hostStopping, _admission) = (roleId, health, hostStopping, new RoleWorkAdmission());

    /// <summary>Whether the owning role has stopped admitting pipeline work.</summary>
    public bool IsRoleQuarantined => _roleId is not null && _roleHealth!.IsRoleFaulted(_roleId);
    /// <summary>Host shutdown token used to interrupt a graceful role drain.</summary>
    public CancellationToken HostStopping => _hostStopping;

    internal Task DrainRoleDeliveriesAsync() => _admission?.CloseAndDrainAsync() ?? Task.CompletedTask;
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
    /// Gets or sets the unique pipeline identifier.
    /// </summary>
    public string Id { get; set; }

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
                if (_acceptingDeliveries) _isNotAvailable = value;
            }
        }
    }

    /// <summary>
    /// Gets or sets the observable tracker used to record runtime state and exceptions.
    /// </summary>
    public ObservableInstanceTracker ObservableTracker { get; set; } = null!;

    /// <summary>
    /// Gets a value indicating whether the pipeline has recorded exceptions.
    /// </summary>
    public bool HasExceptions => ObservableTracker?.HasExceptions ?? false;

    /// <summary>
    /// Initializes a new instance of <see cref="ChannelPipeline"/>.
    /// </summary>
    /// <param name="innerEndpoint">The inner endpoint.</param>
    /// <param name="outerEndpoint">The outer endpoint.</param>
    /// <param name="id">The pipeline identifier.</param>
    /// <param name="observableManager">The observable instance registry.</param>
    /// <param name="logger">The host-owned pipeline logger.</param>
    /// <param name="maxHistorySize">The maximum observable history size.</param>
    /// <param name="groupId">An optional pipeline group identifier.</param>
    internal ChannelPipeline(
        IPipelineEndpoint innerEndpoint,
        IPipelineEndpoint outerEndpoint,
        string id,
        IObservableInstanceRegistry observableManager,
        ILogger<ChannelPipeline> logger,
        int maxHistorySize,
        string? groupId = null)
    {
        InnerEndpoint = innerEndpoint;
        OuterEndpoint = outerEndpoint;
        Id = id;
        GroupId = groupId;
        RegisterComponent(innerEndpoint, PipelineComponentStage.InnerEndpoint, 0);
        RegisterComponent(outerEndpoint, PipelineComponentStage.OuterEndpoint, 0);

        // Register the pipeline with the observable tracker.
        ObservableTracker = observableManager.Register(id, opt =>
        {
            opt.MaxHistorySize = maxHistorySize;
            opt.InstanceName = id;
            opt.InstanceType = typeof(ChannelPipeline);
            opt.GroupId = groupId;
            opt.Logger = logger;
        });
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

    internal IEnumerable<(PipelineComponentInfo Info, object? State)> TypedStages(ChannelGeneration? generation)
    {
        if (TypedPlan is not { } plan) yield break;
        foreach (var direction in new[] { plan.ToLocal, plan.ToPeer }.OfType<ChannelDeliveryPlan>())
        {
            for (var i = 0; i < direction.MiddlewareCount; i++)
            {
                var step = direction.Steps[i];
                var state = GetTypedStageState(generation, direction, i);
                var key = $"{generation?.Id:N}/{direction.Direction}/{i}";
                yield return (new PipelineComponentInfo(step, direction.Direction, i, key, state), state?.Value);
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

    internal (bool IsInitialized, bool IsInitializing, bool IsNotAvailable, string? Error) CaptureInitializationState()
    {
        lock (_initializationGate) return (_isInitialized, _isInitializing, _isNotAvailable, _initializationError);
    }

    /// <summary>
    /// Records exception details in the observable tracker.
    /// </summary>
    /// <param name="exception">The exception that occurred.</param>
    /// <param name="source">The source object that caused the exception.</param>
    /// <param name="description">An optional description of the exception.</param>
    public void CollectException(Exception exception, object source, string? description = null)
    {
        var message = description ?? exception.Message;
        ObservableTracker.RecordState(message, PipelineState.Error, exception);
    }

    /// <summary>
    /// Records a pipeline state transition.
    /// </summary>
    /// <param name="state">The new state.</param>
    /// <param name="message">The state description.</param>
    public void RecordState(PipelineState state, string message)
    {
        ObservableTracker.RecordState(message, state);
    }

    /// <summary>
    /// Records an exception and switches the pipeline to the error state.
    /// </summary>
    /// <param name="exception">The exception instance.</param>
    /// <param name="message">The exception description.</param>
    public void RecordException(Exception exception, string message)
    {
        ObservableTracker.RecordState(message, PipelineState.Error, exception);
    }

    /// <summary>
    /// Gets all recorded exceptions.
    /// </summary>
    public IReadOnlyList<ObservableStateEntry> GetExceptions()
    {
        return ObservableTracker.GetExceptions();
    }

    /// <summary>
    /// Gets the most recent exception records.
    /// </summary>
    public IReadOnlyList<ObservableStateEntry> GetRecentExceptions(int count)
    {
        return ObservableTracker.GetRecentExceptions(count);
    }

    /// <summary>
    /// Sends data through the pipeline.
    /// The data is processed by transform middleware and then dispatched to the opposite endpoint based on its source side.
    /// Caller cancellation follows the entire delivery, including replacement contexts. Host shutdown also cancels role-owned deliveries.
    /// </summary>
    /// <param name="data">The data context to send.</param>
    /// <returns>A task that represents the asynchronous send operation.</returns>
    public async Task SendDataAsync(ChannelDataContext data)
    {
        var cancellationToken = data.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        using var delivery = _admission?.TryEnter();
        if (_roleId is not null && (delivery is null || IsRoleQuarantined)) throw new RoleUnavailableException(_roleId);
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
            using var admitted = generation.Enter();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, generation.Cancellation);
            data.CancellationToken = cancellation.Token;
            try
            {
                await generation.Ready.WaitAsync(cancellation.Token);
                await DeliverAsync(data, cancellation.Token);
            }
            finally { data.CancellationToken = cancellationToken; }
            return;
        }
        if (!_hostStopping.CanBeCanceled)
        {
            await DeliverAsync(data, cancellationToken);
            return;
        }

        using var linked = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _hostStopping) : null;
        data.CancellationToken = linked?.Token ?? _hostStopping;
        try { await DeliverAsync(data, data.CancellationToken); }
        finally { data.CancellationToken = cancellationToken; }
    }

    private async Task DeliverAsync(ChannelDataContext data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TypedPlan is { } typed)
        {
            var toLocal = data.Source == ChannelSide.Outer;
            var direction = (toLocal ? typed.ToLocal : typed.ToPeer)
                ?? throw new InvalidOperationException($"Delivery direction from {data.Source} is disabled on '{Id}'.");
            await direction.DeliverAsync(_services!, data, this, toLocal ? InnerEndpoint : OuterEndpoint, cancellationToken);
            return;
        }
        // Run transform middleware.
        foreach (var middleware in TransformMiddlewares)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                data = await middleware.PassAsync(data);
                data.CancellationToken = cancellationToken;
            }
            catch (Exception ex)
            {
                CollectException(ex, middleware);
                throw;
            }
        }


        cancellationToken.ThrowIfCancellationRequested();
        // Dispatch to the target endpoint.
        try
        {
            if (data.Source == ChannelSide.Outer)
            {
                await DispatchAsync(InnerEndpoint, data);
            }
            else if(data.Source == ChannelSide.Inner)
            {
                await DispatchAsync(OuterEndpoint, data);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            var targetEndpoint = data.Source == ChannelSide.Outer ? InnerEndpoint : OuterEndpoint;
            CollectException(ex, targetEndpoint);
            throw; // Rethrow to preserve the existing behavior.
        }
    }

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
                    try { await endpoint.InitAsync(cancellationToken); }
                    catch (Exception exception)
                    {
                        CollectException(exception, endpoint,
                            $"Data channel '{Id}' failed to initialize communication endpoint {endpoint.GetType().Name}.");
                        throw;
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                _generation?.Open();
                completed = true;
            }
            catch (Exception failure)
            {
                try { await ReleaseEndpointsAsync(); }
                catch (Exception cleanup)
                {
                    var combined = new AggregateException(failure, cleanup);
                    if (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                        throw combined;
                    initializationError = combined.Message;
                }
                throw;
            }
        }
        catch (Exception exception)
        {
            initializationError ??= exception.Message;
            throw;
        }
        finally
        {
            lock (_initializationGate)
            {
                _isInitialized = completed;
                if (!completed) _isNotAvailable = true;
                _isInitializing = false;
                _initializationError = initializationError;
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

    /// <summary>Stops endpoints without retiring definitions or observable history. Cleanup cannot be abandoned.</summary>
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
                CollectException(failure, this);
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
                CollectException(error, endpoints[i]);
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
            lock (_initializationGate) _initializationError = failure.Message;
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

            try { await ReleaseEndpointsAsync(); }
            finally { ObservableTracker?.Dispose(); }
        }
        finally { _lifecycleLock.Release(); }
    }
}
