using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Models;

namespace Monica.DataChannel.Pipeline;

/// <summary>
/// Represents a data pipeline.
/// Acts as the core component of a data channel and is responsible for data transport, transformation, and processing.
/// Manages how endpoints and middleware are connected and coordinated.
/// </summary>
public sealed class ChannelPipeline
{
    private readonly object _initializationGate = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    // Null before first use. An empty list means all resources were released, including constructor resources.
    private List<CommunicationEndpointBase>? _ownedEndpoints;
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
    private readonly Metrics.MessageMetrics? _metrics;
    private readonly IServiceProvider _services;
    internal ChannelPlan Plan { get; }
    private volatile ChannelGeneration? _generation;
    internal ChannelGeneration? CurrentGeneration => _generation;
    internal Guid Generation => _generation?.Id ?? Guid.Empty;
    /// <summary>Whether the channel has closed admission. Source adapters retain unsettled input for redelivery.</summary>
    public bool IsIngressClosed
    {
        get { lock (_initializationGate) return !_acceptingDeliveries || _generation?.Closing == true; }
    }
    private ChannelOutputTracker? _localOutput;
    private ChannelOutputTracker? _peerOutput;

    internal PipelineComponentInfo DescribeEndpoint(bool local, bool details)
    {
        var endpoint = local ? LocalEndpoint : PeerEndpoint;
        var output = local ? _localOutput : _peerOutput;
        return new PipelineComponentInfo(endpoint, local ? Plan.Local : Plan.Peer, local, InstanceId, details)
        {
            OutputStatus = output?.Capture((endpoint as IChannelOutput)?.IsOutputAvailable)
        };
    }

    internal Task DispatchAsync(CommunicationEndpointBase destination, object? message, ChannelWriteContext context) =>
        (destination == PeerEndpoint ? _peerOutput : _localOutput)!.DispatchAsync(destination, message, context);

    internal CommunicationEndpointBase? LocalEndpoint { get; }
    internal CommunicationEndpointBase? PeerEndpoint { get; }

    /// <summary>Host-local channel ID.</summary>
    public string Id => Plan.Id;
    /// <summary>Registration identity retained across restarts.</summary>
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    /// <summary>Optional operational group.</summary>
    public string? GroupId => Plan.GroupId;

    /// <summary>Whether the current generation has completed startup.</summary>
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

    internal ChannelPipeline(ChannelPlan plan, CommunicationEndpointBase? local, CommunicationEndpointBase? peer,
        IServiceProvider services, ILogger<ChannelPipeline> logger, Metrics.MessageMetrics? metrics)
    {
        Plan = plan;
        Logger = logger;
        _services = services;
        _metrics = metrics;
        LocalEndpoint = local;
        PeerEndpoint = peer;
        if (local is not null)
        {
            local.Pipe = this;
            local.Ingress = ChannelFlow.LocalToPeer;
        }
        if (peer is not null)
        {
            peer.Pipe = this;
            peer.Ingress = ChannelFlow.PeerToLocal;
        }
    }

    internal IEnumerable<CommunicationEndpointBase> GetEndpoints()
    {
        if (LocalEndpoint is not null) yield return LocalEndpoint;
        if (PeerEndpoint is not null) yield return PeerEndpoint;
    }

    internal Middlewares.MessageCapture? ResolveCapture(string key)
    {
        var generation = _generation;
        if (generation is null) return null;
        var parts = key.Split('/');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out var id) || id != generation.Id
            || !int.TryParse(parts[2], out var index)) return null;
        var direction = parts[1] switch
        {
            nameof(ChannelFlow.PeerToLocal) => Plan.ToLocal,
            nameof(ChannelFlow.LocalToPeer) => Plan.ToPeer,
            _ => null
        };
        if (direction is null || (uint)index >= (uint)direction.MiddlewareCount) return null;
        if (direction.Steps[index].CaptureCapacity is not { } capacity) return null;
        return generation.GetStage(direction.Direction, index, this)
            .GetOrCreate(() => new Middlewares.MessageCapture(capacity));
    }

    internal IEnumerable<PipelineComponentInfo> Stages(ChannelGeneration? generation, bool includeDetails)
    {
        foreach (var direction in new[] { Plan.ToLocal, Plan.ToPeer }.OfType<ChannelDeliveryPlan>())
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

    internal (bool IsInitialized, bool IsInitializing, bool IsNotAvailable, string? Error, DateTime UpdatedAt) CaptureInitializationState()
    {
        lock (_initializationGate) return (_isInitialized, _isInitializing, _isNotAvailable, _initializationError, _updatedAt);
    }

    internal Task<FilterResult> DeliverAsync(ChannelFlow direction, object? message, CancellationToken token) =>
        DeliverAsync(message, new ChannelWriteContext(direction, token));

    internal async Task<FilterResult> DeliverAsync(object? message, ChannelWriteContext context)
    {
        var caller = context.CancellationToken;
        caller.ThrowIfCancellationRequested();
        ChannelGeneration generation;
        lock (_initializationGate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (!_acceptingDeliveries || _generation is null)
                throw new InvalidOperationException($"Data channel '{Id}' is not running. Start its setup explicitly before sending.");
            generation = _generation;
            generation.Enter();
        }
        try
        {
            using var cancellation = caller.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(caller, generation.Cancellation) : null;
            context.CancellationToken = cancellation?.Token ?? generation.Cancellation;
            await generation.Ready.WaitAsync(context.CancellationToken);
            await DeliverCoreAsync(message, context);
            return context.Filter;
        }
        finally
        {
            generation.Leave();
        }
    }

    private async Task DeliverCoreAsync(object? message, ChannelWriteContext data)
    {
        var cancellationToken = data.CancellationToken;
        var toLocal = data.Direction == ChannelFlow.PeerToLocal;
        var progress = toLocal ? Inbound : Outbound;
        var direction = toLocal ? nameof(ChannelFlow.PeerToLocal) : nameof(ChannelFlow.LocalToPeer);
        var started = Stopwatch.GetTimestamp();
        using var activity = ActivitySource.StartActivity("channel.deliver");
        activity?.SetTag("channel.id", Id);
        activity?.SetTag("channel.instance.id", InstanceId);
        activity?.SetTag("channel.direction", direction);
        progress.Receive();
        var result = "failed";
        var destination = toLocal ? LocalEndpoint : PeerEndpoint;
        var plan = toLocal ? Plan.ToLocal : Plan.ToPeer;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plan is null) throw new InvalidOperationException($"Direction {direction} is disabled on '{Id}'.");
            await plan.DeliverAsync(_services, message, data, this, destination, cancellationToken);
            if (data.Filter.ReasonCode is { } reason)
            {
                activity?.SetTag("channel.filter.reason", reason);
                progress.Filter();
                result = "filtered";
                return;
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
            var stage = data.FailureStage;
            var component = plan is not null && (uint)stage < (uint)plan.Steps.Length ? plan.Steps[stage].ComponentType
                : stage < 0 ? typeof(IServiceProvider) : destination?.GetType() ?? typeof(ChannelPipeline);
            Logger.LogError(error,
                "Delivery failed on {ChannelId} {ChannelInstanceId}, {Direction}, stage {StageIndex} ({ComponentType}).",
                Id, InstanceId, direction, stage, component.FullName);
            throw;
        }
        finally
        {
            activity?.SetTag("channel.result", result);
            _metrics?.RecordDelivery(data.Direction, result, started);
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

            if (_generation is not null || _ownedEndpoints is { Count: > 0 }) await ReleaseEndpointsAsync();
            cancellationToken.ThrowIfCancellationRequested();
            _ownedEndpoints = GetEndpoints().ToList();
            var initializing = typeof(ChannelPipeline);
            try
            {
                _generation = new ChannelGeneration();
                _localOutput = Plan.ToLocal is { HasReceiver: false } ? new(_metrics, TimeProvider.System) : null;
                _peerOutput = Plan.ToPeer is { HasReceiver: false } ? new(_metrics, TimeProvider.System) : null;
                lock (_initializationGate)
                {
                    _isNotAvailable = false;
                    _acceptingDeliveries = true;
                }
                foreach (var endpoint in _ownedEndpoints)
                {
                    initializing = endpoint.GetType();
                    await endpoint.InitAsync(cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                _generation.Open();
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
        var endpoints = _ownedEndpoints ??= GetEndpoints().ToList();
        List<Exception>? failures = null;
        var generation = _generation;
        if (generation is { Closing: false })
        {
            try { await generation.DrainAsync(endpoints.OfType<IChannelIngress>(), Plan.DrainTimeout); }
            catch (Exception failure)
            {
                Logger.LogError(failure, "Ingress drain failed on {ChannelId} {ChannelInstanceId}.", Id, InstanceId);
                (failures ??= []).Add(failure);
            }
        }
        // Retry only failed releases.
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
                    endpoints[i].GetType().FullName, Id, InstanceId);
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
