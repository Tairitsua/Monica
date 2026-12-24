using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.Execution;
using Monica.Core.HostedService.Models;
using Monica.Core.HostedService.Services.Support;

namespace Monica.Core.HostedService.Abstractions;

/// <summary>
/// Base class for observable <see cref="IHostedService"/> implementations with lifecycle state and structured logging.
/// </summary>
public abstract class MoHostedService : IHostedService, IMoHostedService
{
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private HostedServiceRuntimeInfo? _runtimeInfo;

    /// <summary>
    /// Initializes an observable hosted service with dependencies owned by the current host.
    /// </summary>
    /// <param name="serviceScopeFactory">Creates operation scopes for lifecycle and finite work-item behaviors.</param>
    /// <param name="logger">The logger for the concrete hosted service.</param>
    protected MoHostedService(
        IServiceScopeFactory serviceScopeFactory,
        ILogger logger)
    {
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
    /// Gets the heartbeat interval (always null for MoHostedService, only applicable to MoBackgroundService)
    /// </summary>
    public virtual TimeSpan? HeartbeatInterval => null;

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
        HostedServiceState? newState,
        Exception? exception = null,
        LogLevel? logLevel = null)
    {
        RuntimeInfo.Record(Logger, message, newState, exception, logLevel);
    }

    /// <summary>
    /// Starts the hosted service through a non-overridable template that surrounds all derived startup hooks
    /// with the shared execution pipeline.
    /// </summary>
    /// <param name="cancellationToken">Signals that application startup is being aborted.</param>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await ExecuteLifecycleAsync(
                HostedServiceExecutionPoints.Start,
                HostedServiceLifecyclePhase.Start,
                async () =>
                {
                    RecordState("Service starting", HostedServiceState.Starting);
                    RuntimeInfo.StartedAt = DateTime.UtcNow;

                    await OnStartingAsync(cancellationToken).ConfigureAwait(false);

                    if (RuntimeInfo.CurrentState == HostedServiceState.Starting)
                    {
                        RecordState("Service started successfully", HostedServiceState.Running);
                    }

                    await OnStartedAsync(cancellationToken).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordState("Service start failed", HostedServiceState.Faulted, ex);
            throw;
        }
    }

    /// <summary>
    /// Stops the hosted service through a non-overridable template that surrounds all derived shutdown hooks
    /// with the shared execution pipeline.
    /// </summary>
    /// <param name="cancellationToken">Signals the graceful-shutdown deadline.</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteLifecycleAsync(
                HostedServiceExecutionPoints.Stop,
                HostedServiceLifecyclePhase.Stop,
                async () =>
                {
                    RecordState("Service stopping", HostedServiceState.Stopping);

                    await OnStoppingAsync(cancellationToken).ConfigureAwait(false);

                    RuntimeInfo.StoppedAt = DateTime.UtcNow;
                    RecordState("Service stopped successfully", HostedServiceState.Stopped);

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
    /// Called during service startup, before the service is marked as running.
    /// The hook executes inside the hosted-service start pipeline.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    protected virtual Task OnStartingAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Called after the service has started successfully and before the hosted-service start pipeline completes.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    protected virtual Task OnStartedAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Called during service shutdown, before the service is marked as stopped.
    /// The hook executes inside the hosted-service stop pipeline.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    protected virtual Task OnStoppingAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Called after the service has stopped successfully and before the hosted-service stop pipeline completes.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    protected virtual Task OnStoppedAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    /// <summary>
    /// Resolves and executes one finite scoped work item through the shared execution pipeline.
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

    private async Task ExecuteLifecycleAsync(
        ExecutionPoint point,
        HostedServiceLifecyclePhase phase,
        Func<Task> terminal,
        CancellationToken cancellationToken)
    {
        await HostedServiceExecutionAdapter.ExecuteLifecycleAsync(
            _serviceScopeFactory,
            this,
            ServiceName,
            point,
            phase,
            terminal,
            cancellationToken)
            .ConfigureAwait(false);
    }
}
