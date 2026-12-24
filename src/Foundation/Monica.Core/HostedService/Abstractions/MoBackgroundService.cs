using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Models;
using Monica.Core.HostedService.Services.Support;
using Monica.Modules;

namespace Monica.Core.HostedService.Abstractions;

/// <summary>
/// Base class for observable BackgroundService implementations with built-in state management,
/// structured logging, and heartbeat monitoring.
/// </summary>
public abstract class MoBackgroundService : BackgroundService, IMoHostedService
{
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly ModuleHostedServiceOption _options;
    private HostedServiceRuntimeInfo? _runtimeInfo;

    private CancellationTokenSource? _heartbeatCts;
    private Task? _heartbeatTask;
    // A stopping hook can cancel work before BackgroundService.StopAsync cancels the loop token.
    private volatile bool _stopRequested;

    /// <summary>
    /// Initializes an observable background service with dependencies owned by the current host.
    /// </summary>
    /// <param name="options">The shared hosted-service options.</param>
    /// <param name="serviceScopeFactory">Creates operation scopes for lifecycle and finite work-item behaviors.</param>
    /// <param name="logger">The logger for the concrete background service.</param>
    protected MoBackgroundService(
        IOptions<ModuleHostedServiceOption> options,
        IServiceScopeFactory serviceScopeFactory,
        ILogger logger)
    {
        _options = options.Value;
        _serviceScopeFactory = serviceScopeFactory;
        Logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Gets the host-owned logger shared by the service and its lifecycle diagnostics.</summary>
    protected ILogger Logger { get; }

    /// <summary>
    /// Gets the name of the service for identification purposes
    /// </summary>
    public virtual string ServiceName => GetType().Name;

    /// <summary>
    /// Gets the optional key that distinguishes this hosted-service instance from other instances of the same type.
    /// </summary>
    public virtual string? ServiceKey => null;

    /// <summary>
    /// Gets the observable group identifier used to group related hosted services.
    /// Return null to leave the service ungrouped.
    /// </summary>
    public virtual string? ServiceGroupId => null;

    /// <summary>
    /// Gets the heartbeat interval for this service (null to disable heartbeat)
    /// </summary>
    public virtual TimeSpan? HeartbeatInterval => _options.DefaultHeartbeatInterval;

    /// <summary>
    /// Gets the runtime information for this service.
    /// </summary>
    public HostedServiceRuntimeInfo RuntimeInfo => LazyInitializer.EnsureInitialized(ref _runtimeInfo,
        () => new HostedServiceRuntimeInfo(ServiceName, GetType(), ServiceKey, ServiceGroupId)
        {
            HeartbeatInterval = HeartbeatInterval
        });

    /// <summary>Updates lifecycle facts when a state is supplied and emits one structured service log.
    /// Log severity never controls lifecycle or readiness. Use a safe status message without payloads.</summary>
    protected void RecordState(string message,
        HostedServiceState? newState = null,
        Exception? exception = null,
        LogLevel? logLevel = null)
    {
        RuntimeInfo.Record(Logger, message, newState, exception, logLevel);
    }

    private async Task StopHeartbeatAsync()
    {
        var source = Interlocked.Exchange(ref _heartbeatCts, null);
        if (source is null) return;
        await source.CancelAsync().ConfigureAwait(false);
        if (_heartbeatTask is not null) await _heartbeatTask.ConfigureAwait(false);
        source.Dispose();
    }

    /// <summary>Starts the periodic heartbeat observer for the background loop.</summary>
    private void StartHeartbeat()
    {
        if (HeartbeatInterval == null || HeartbeatInterval.Value <= TimeSpan.Zero)
            return;

        _heartbeatCts = new CancellationTokenSource();
        var heartbeatToken = _heartbeatCts.Token;
        // Let the loop observe cancellation even when shutdown precedes its scheduled execution.
        // Capture the token so queued execution does not access the source after disposal.
        _heartbeatTask = Task.Run(async () =>
        {
            while (!heartbeatToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(HeartbeatInterval.Value, heartbeatToken);
                    RuntimeInfo.LastHeartbeat = DateTime.UtcNow;
                    await OnHeartbeatAsync(heartbeatToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "{ServiceName} ({InstanceId}) heartbeat error", ServiceName, RuntimeInfo.InstanceId);
                }
            }
        });
    }

    /// <summary>
    /// Called on each heartbeat tick (override for custom heartbeat logic)
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    protected virtual Task OnHeartbeatAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Starts the background service through the shared execution pipeline.
    /// Derived services customize startup through <see cref="OnStartingAsync"/> and
    /// <see cref="OnStartedAsync"/> so their work remains inside the lifecycle boundary.
    /// </summary>
    /// <param name="cancellationToken">Signals that application startup is being aborted.</param>
    public sealed override async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await HostedServiceExecutionAdapter.ExecuteLifecycleAsync(
                _serviceScopeFactory,
                this,
                ServiceName,
                HostedServiceExecutionPoints.Start,
                HostedServiceLifecyclePhase.Start,
                async () =>
                {
                    RecordState("Service starting", HostedServiceState.Starting);
                    RuntimeInfo.StartedAt = DateTime.UtcNow;

                    await OnStartingAsync(cancellationToken).ConfigureAwait(false);
                    StartHeartbeat();
                    if (RuntimeInfo.CurrentState == HostedServiceState.Starting)
                        RecordState("Service started, executing background work", HostedServiceState.Running);
                    await base.StartAsync(cancellationToken).ConfigureAwait(false);
                    await OnStartedAsync(cancellationToken).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopHeartbeatAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            RecordState("Service start failed", HostedServiceState.Faulted, ex);
            await StopHeartbeatAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Stops the background service through the shared execution pipeline.
    /// Derived services customize shutdown through <see cref="OnStoppingAsync"/> and
    /// <see cref="OnStoppedAsync"/> so all cleanup remains inside the lifecycle boundary.
    /// </summary>
    /// <param name="cancellationToken">Signals the graceful-shutdown deadline.</param>
    public sealed override async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopRequested = true;
        try
        {
            await HostedServiceExecutionAdapter.ExecuteLifecycleAsync(
                _serviceScopeFactory,
                this,
                ServiceName,
                HostedServiceExecutionPoints.Stop,
                HostedServiceLifecyclePhase.Stop,
                async () =>
                {
                    RecordState("Service stopping", HostedServiceState.Stopping);
                    try
                    {
                        await OnStoppingAsync(cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { await StopHeartbeatAsync().ConfigureAwait(false); }
                        finally { await base.StopAsync(cancellationToken).ConfigureAwait(false); }
                    }

                    RuntimeInfo.StoppedAt = DateTime.UtcNow;
                    RecordState("Service stopped", HostedServiceState.Stopped);
                    await OnStoppedAsync(cancellationToken).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordState("Service stop failed", HostedServiceState.Faulted, ex);
        }
    }

    /// <summary>
    /// Performs derived startup work before the permanent background operation starts.
    /// The hook executes inside the hosted-service start pipeline.
    /// </summary>
    /// <param name="cancellationToken">Signals that application startup is being aborted.</param>
    protected virtual Task OnStartingAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Runs after the host schedules <see cref="ExecuteBackgroundAsync"/> and before the start pipeline completes.
    /// The loop may begin before or after this hook. Await an explicit readiness signal if ordering matters.
    /// </summary>
    /// <param name="cancellationToken">Signals that application startup is being aborted.</param>
    protected virtual Task OnStartedAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Performs derived shutdown work before the permanent background operation is stopped.
    /// The hook executes inside the hosted-service stop pipeline.
    /// </summary>
    /// <param name="cancellationToken">Signals the graceful-shutdown deadline.</param>
    protected virtual Task OnStoppingAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Performs derived shutdown work after the permanent background operation has stopped.
    /// The hook executes before the hosted-service stop pipeline completes.
    /// </summary>
    /// <param name="cancellationToken">Signals the graceful-shutdown deadline.</param>
    protected virtual Task OnStoppedAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Wraps ExecuteAsync to track state and handle errors
    /// </summary>
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (RuntimeInfo.CurrentState == HostedServiceState.Running)
                RecordState("Executing background work", HostedServiceState.Executing);
            await ExecuteBackgroundAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested || _stopRequested)
        {
            Logger.LogDebug("{ServiceName} background work cancelled", ServiceName);
        }
        catch (Exception ex)
        {
            RecordState("Background work failed", HostedServiceState.Faulted, ex);
            await StopHeartbeatAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs the background work for this service. A normal return preserves the last recorded state.
    /// </summary>
    /// <param name="stoppingToken">Signals shutdown after the stopping hook runs.</param>
    /// <remarks>
    /// Cancellation escaping the loop during shutdown, even while <see cref="OnStoppingAsync"/> runs, ends quietly.
    /// An unhandled exception, including cancellation before shutdown, records <see cref="HostedServiceState.Faulted"/>,
    /// and stops the heartbeat. The base class does not stop the host.
    /// </remarks>
    protected abstract Task ExecuteBackgroundAsync(CancellationToken stoppingToken);

    /// <summary>
    /// Resolves and executes one finite scoped work item through the shared execution pipeline.
    /// The permanent background loop itself is intentionally never wrapped in business behaviors.
    /// </summary>
    /// <typeparam name="TWorkItem">The scoped work-item implementation.</typeparam>
    /// <param name="cancellationToken">Signals that the hosted service is stopping.</param>
    protected Task ExecuteWorkItemAsync<TWorkItem>(CancellationToken cancellationToken)
        where TWorkItem : class, IHostedServiceWorkItem
    {
        return HostedServiceExecutionAdapter.ExecuteWorkItemAsync<TWorkItem>(
            _serviceScopeFactory,
            this,
            ServiceName,
            cancellationToken);
    }

    /// <summary>
    /// Resolves and executes one finite typed scoped work item through the shared execution pipeline.
    /// The permanent background loop itself is intentionally never wrapped in business behaviors.
    /// </summary>
    /// <typeparam name="TWorkItem">The scoped work-item implementation.</typeparam>
    /// <typeparam name="TInput">The work-item input type.</typeparam>
    /// <typeparam name="TResult">The work-item result type.</typeparam>
    /// <param name="input">The work-item input.</param>
    /// <param name="cancellationToken">Signals that the hosted service is stopping.</param>
    protected Task<TResult> ExecuteWorkItemAsync<TWorkItem, TInput, TResult>(
        TInput input,
        CancellationToken cancellationToken)
        where TWorkItem : class, IHostedServiceWorkItem<TInput, TResult>
    {
        return HostedServiceExecutionAdapter.ExecuteWorkItemAsync<TWorkItem, TInput, TResult>(
            _serviceScopeFactory,
            this,
            ServiceName,
            input,
            cancellationToken);
    }

    /// <summary>
    /// Disposes resources
    /// </summary>
    public override void Dispose()
    {
        using var heartbeat = Interlocked.Exchange(ref _heartbeatCts, null);
        heartbeat?.Cancel();
        base.Dispose();
    }
}
