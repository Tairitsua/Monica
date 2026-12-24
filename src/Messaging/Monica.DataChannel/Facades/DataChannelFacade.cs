using Monica.Core.Authorization;
using Monica.Core.Identity;
using Monica.DataChannel.Services;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.Extensions;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.Results;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Models;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Facades;

/// <summary>Provides host-facing detached management evidence and real DataChannel operations.</summary>
/// <param name="authorizer">Checks the current caller on each operation.</param>
/// <param name="manager">Manager exposing channels owned by this host.</param>
/// <param name="logger">Host-owned logger for management failures.</param>
/// <param name="lifecycle">The host-owned setup lifecycle and admission boundary.</param>
/// <param name="caller">Resolves the current interactive or HTTP caller for each lifecycle command.</param>
/// <param name="monitor">Optional local exception retention. Channel state remains available when disabled.</param>
/// <param name="initialization">Shares the initiating operator only with explicit startup work.</param>
public sealed class DataChannelFacade(
    IPermissionAuthorizer authorizer,
    IDataChannelManager manager, ILogger<DataChannelFacade> logger, IDataChannelLifecycle lifecycle,
    ICallerPrincipalResolver caller, DataChannelInitializationContext initialization, IExceptionMonitor? monitor = null)
{
    /// <summary>Lists setups without constructing held implementations.</summary>
    /// <returns>Detached lifecycle evidence for every registered setup.</returns>
    public Task<Result<IReadOnlyList<DataChannelSetupSnapshot>>> GetSetupsAsync() =>
        CaptureAsync(DataChannelPermissions.View, lifecycle.GetSetups, "read channel setups");

    /// <summary>Explicitly starts one eligible setup; unrelated autonomous resources remain held.</summary>
    /// <param name="id">Exact identity from <see cref="GetSetupsAsync"/>.</param>
    /// <param name="cancellationToken">Cancels admission and initialization; rollback always drains.</param>
    /// <returns>Success when all channels initialized, or a failure identifying partial startup. Successful peers stay live.</returns>
    public Task<Result> StartSetupAsync(string id, CancellationToken cancellationToken = default) =>
        ExecuteSetupAsync(id, () => lifecycle.StartSetupAsync(id, cancellationToken), cancellationToken);

    /// <summary>Stops one setup and awaits actual endpoint cleanup.</summary>
    /// <param name="id">Exact setup identity.</param>
    /// <param name="cancellationToken">Cancels admission; admitted cleanup cannot be abandoned.</param>
    /// <returns>Success after cleanup, or the lifecycle failure.</returns>
    public Task<Result> StopSetupAsync(string id, CancellationToken cancellationToken = default) =>
        ExecuteSetupAsync(id, () => lifecycle.StopSetupAsync(id, cancellationToken), cancellationToken);

    /// <summary>Restarts a setup using its existing definitions and frozen configuration.</summary>
    /// <param name="id">Exact setup identity.</param>
    /// <param name="cancellationToken">Cancels admission and initialization; cleanup always drains.</param>
    /// <returns>Success after replacement initialization, or the lifecycle failure.</returns>
    public Task<Result> RestartSetupAsync(string id, CancellationToken cancellationToken = default) =>
        ExecuteSetupAsync(id, () => lifecycle.RestartSetupAsync(id, cancellationToken), cancellationToken);

    private async Task<Result> ExecuteSetupAsync(string id, Func<Task> command, CancellationToken cancellationToken)
    {
        var principal = await caller.GetPrincipalAsync(cancellationToken);
        var decision = await authorizer.AuthorizeAsync(principal, DataChannelPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();
        using var operation = initialization.BeginManual(principal);

        try { await command(); return Result.Success(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            // Each failed endpoint logs its own exception. This operation only summarizes their outcome.
            if (exception is PipelineRollbackException or not AggregateException)
                logger.LogError(exception, "DataChannel setup operation failed for {SetupId}.", id);
            return Result.Failure(exception is ChannelStartupException startup
                ? startup.Summary : "The channel setup operation failed.");
        }
    }

    /// <summary>
    /// Captures directory and exception summary without loading metadata or retained messages. Status and
    /// different channels are independent reads; this does not claim atomic host-wide consistency.
    /// </summary>
    /// <param name="cancellationToken">Cancels before and between channel reads.</param>
    /// <returns>Complete detached evidence, or a failed result without partial data.</returns>
    public Task<Result<DataChannelManagementSnapshot>> GetManagementSnapshotAsync(CancellationToken cancellationToken = default) =>
        CaptureAsync(DataChannelPermissions.View, () =>
        {
            var capturedAt = DateTime.UtcNow;
            var statuses = new List<DataChannelStatusInfo>();
            var summaries = new List<DataChannelExceptionSummaryItem>();
            foreach (var channel in manager.FetchAll())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var status = CaptureStatus(channel);
                statuses.Add(status);
                summaries.Add(CaptureExceptionSummary(channel, status.CapturedAt, status.Exceptions));
            }
            return new DataChannelManagementSnapshot
            {
                CapturedAt = capturedAt,
                Setups = lifecycle.GetSetups(),
                Channels = statuses,
                ExceptionSummary = BuildExceptionSummary(capturedAt, summaries)
            };
        }, "retrieve DataChannel management evidence", cancellationToken);

    /// <summary>Captures registered channel identity, topology, initialization state and exception counts.</summary>
    /// <param name="cancellationToken">Cancels before and between channel reads.</param>
    /// <returns>Detached channel captures in manager order.</returns>
    public Task<Result<List<DataChannelStatusInfo>>> GetChannelsStatusAsync(CancellationToken cancellationToken = default) =>
        CaptureAsync(DataChannelPermissions.View, () => manager.FetchAll().Select(channel =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CaptureStatus(channel);
        }).ToList(), "retrieve DataChannel status information", cancellationToken);

    /// <summary>Runs real endpoint initialization; concurrent attempts fail explicitly and cancellation propagates.</summary>
    /// <param name="id">Exact channel identifier.</param>
    /// <param name="cancellationToken">Cancels the admitted endpoint operation.</param>
    /// <returns>The completed operation result, never early success for another active attempt.</returns>
    public async Task<Result> ReInitializeChannelAsync(string id, CancellationToken cancellationToken = default)
    {
        var principal = await caller.GetPrincipalAsync(cancellationToken);
        var decision = await authorizer.AuthorizeAsync(principal, DataChannelPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();
        using var operation = initialization.BeginManual(principal);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var channel = manager.Fetch(id);
            if (channel is null) return Result.Failure($"DataChannel '{id}' was not found.");
            await channel.ReInitialize(cancellationToken);
            return Result.Success().WithMessage("DataChannel reinitialized successfully.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // The pipeline already logged the endpoint failure for this registration.
            logger.LogWarning("Failed to reinitialize DataChannel {DataChannelId}.", id);
            return Result.Failure("Failed to reinitialize the channel.");
        }
    }

    /// <summary>Reads one channel's component metadata and information values. A stale registration fails the read.</summary>
    public Task<Result<DataChannelStatusInfo>> GetChannelDetailsAsync(string id, string registrationId,
        CancellationToken cancellationToken = default) => CaptureAsync(DataChannelPermissions.View,
        () => CaptureStatus(RequireChannel(id, registrationId), includeDetails: true),
        $"inspect DataChannel '{id}'", cancellationToken);

    /// <summary>Reads exception details for one registration. Omit the registration only on an initial lookup by ID.</summary>
    public Task<Result<DataChannelExceptionInfo>> GetChannelExceptionsAsync(string id, int count = 10,
        CancellationToken cancellationToken = default, string? registrationId = null) => CaptureAsync(DataChannelPermissions.View, () =>
        {
            var pipe = RequireChannel(id, registrationId).Pipe;
            var window = monitor?.Read(pipe.Id, pipe.InstanceId, includeDetails: count > 0);
            return new DataChannelExceptionInfo
            {
                ChannelId = pipe.Id,
                RegistrationId = pipe.InstanceId,
                RequestedCount = count,
                Summary = window is null ? null : window with { Entries = [] },
                Exceptions = window?.Entries.Reverse().Take(Math.Max(0, count)).ToList() ?? []
            };
        }, $"retrieve exception information for DataChannel '{id}'", cancellationToken);

    /// <summary>Builds exception aggregates without retrieving exception details.</summary>
    /// <param name="cancellationToken">Cancels before and between channel reads.</param>
    /// <returns>Retained and lifetime exception statistics, including channel capture times.</returns>
    public Task<Result<DataChannelExceptionSummaryInfo>> GetExceptionSummaryAsync(CancellationToken cancellationToken = default) =>
        CaptureAsync(DataChannelPermissions.View, () =>
        {
            var capturedAt = DateTime.UtcNow;
            var items = manager.FetchAll().Select(channel =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CaptureExceptionSummary(channel, DateTime.UtcNow, monitor?.Read(channel.Id, channel.Pipe.InstanceId));
            }).ToList();
            return BuildExceptionSummary(capturedAt, items);
        }, "retrieve the DataChannel exception summary", cancellationToken);

    /// <summary>Clears retained exceptions for exactly one current registration. Counters and health are preserved.</summary>
    public async Task<Result> ClearChannelExceptionsAsync(string id, string registrationId)
    {
        var decision = await authorizer.AuthorizeAsync(DataChannelPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            var pipe = RequireChannel(id).Pipe;
            if (pipe.InstanceId != registrationId) return Result.Failure(REGISTRATION_CHANGED);
            if (monitor is null) return Result.Failure("Local exception retention is disabled.");
            monitor.Clear(pipe.Id, pipe.InstanceId);
            return Result.Success().WithMessage("Retained channel exceptions cleared.");
        }
        catch (ChannelLookupException exception) { return Result.Failure(exception.Message); }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to clear retained history for DataChannel {DataChannelId}.", id);
            return Result.Failure("Failed to clear retained channel history.");
        }
    }

    /// <summary>Resolves an exact live host-owned middleware using an opaque channel-local registration key.</summary>
    /// <typeparam name="T">The required middleware contract.</typeparam>
    /// <param name="channelId">Exact channel identifier.</param>
    /// <param name="componentKey">Owner-issued key from a component capture.</param>
    /// <returns>The original live middleware, or failure for missing, removed, replaced or transient registrations.</returns>
    public Task<Result<T?>> GetMiddlewareByKeyAsync<T>(string channelId, string componentKey) where T : class =>
        CaptureAsync<T?>(DataChannelPermissions.Debug, () =>
        {
            var pipe = RequireChannel(channelId).Pipe;
            var middleware = pipe.ResolveMiddleware(componentKey) as object
                ?? pipe.ResolveTypedState(componentKey);
            return middleware is not TransientComponentProxyBase && middleware is T value ? value :
                throw new ChannelLookupException($"Middleware registration '{componentKey}' is unavailable in DataChannel '{channelId}'.");
        }, $"retrieve middleware registration '{componentKey}' from DataChannel '{channelId}'");

    /// <summary>Resolves a persistent middleware by declared CLR short name, rejecting ambiguous matches.</summary>
    /// <typeparam name="T">The required middleware contract.</typeparam>
    /// <param name="channelId">Exact channel identifier.</param>
    /// <param name="middlewareName">Declared CLR short name; use a component key for repeated names.</param>
    /// <returns>The unique live middleware, or a failed result when missing, ambiguous or transient.</returns>
    public Task<Result<T?>> GetMiddlewareAsync<T>(string channelId, string middlewareName) where T : class =>
        CaptureAsync<T?>(DataChannelPermissions.Debug, () =>
        {
            var matches = RequireChannel(channelId).Pipe.GetMiddlewares().Where(component =>
                (component is TransientComponentProxyBase proxy ? proxy.DeclaredComponentType : component.GetType()).Name == middlewareName).ToList();
            if (matches.Count > 1)
                throw new ChannelLookupException($"Middleware name '{middlewareName}' is ambiguous in DataChannel '{channelId}'; use its component key.");
            return matches.SingleOrDefault() is T value && value is not TransientComponentProxyBase ? value :
                throw new ChannelLookupException($"Middleware '{middlewareName}' was not found in DataChannel '{channelId}'.");
        }, $"retrieve middleware '{middlewareName}' from DataChannel '{channelId}'");

    private const string REGISTRATION_CHANGED = "The channel registration has changed. Refresh before continuing.";

    private DataChannel RequireChannel(string id, string? registrationId = null)
    {
        var channel = manager.Fetch(id) ?? throw new ChannelLookupException($"DataChannel '{id}' was not found.");
        if (registrationId is not null && registrationId != channel.Pipe.InstanceId)
            throw new ChannelLookupException(REGISTRATION_CHANGED);
        return channel;
    }

    private DataChannelStatusInfo CaptureStatus(DataChannel channel, bool includeDetails = false)
    {
        var plan = channel.Pipe.TypedPlan;
        var components = channel.Pipe.GetComponentRegistrations().Select(registration => new PipelineComponentInfo(registration,
            registration.Stage == PipelineComponentStage.InnerEndpoint && plan?.Local is Providers.Default.DefaultEndpointOptions
                ? plan.LocalDeclaration : null, includeDetails)
        {
            OutputStatus = channel.Pipe.CaptureOutput(registration)
        }).ToList();
        var generation = channel.Pipe.CurrentGeneration;
        components.AddRange(channel.Pipe.TypedStages(generation, includeDetails));
        var initialization = channel.Pipe.CaptureInitializationState();
        return new DataChannelStatusInfo
        {
            Id = channel.Id,
            GroupId = channel.Pipe.GroupId,
            Flow = plan?.Flow,
            Generation = generation?.Id,
            LocalContract = plan is null ? null : ChannelEndpointContract.From(plan.Local, plan.ToPeer, plan.ToLocal,
                typeof(ApplicationEndpointOptions).IsAssignableFrom(plan.LocalDeclaration)),
            PeerContract = plan is null ? null : ChannelEndpointContract.From(plan.Peer, plan.ToLocal, plan.ToPeer),
            CapturedAt = DateTime.UtcNow,
            RegistrationId = channel.Pipe.InstanceId,
            RegisteredAt = channel.Pipe.RegisteredAt,
            Inbound = channel.Pipe.Inbound.Capture(),
            Outbound = channel.Pipe.Outbound.Capture(),
            Exceptions = monitor?.Read(channel.Id, channel.Pipe.InstanceId),
            Middlewares = components.Where(component => component.Stage is PipelineComponentStage.EndpointConfiguration or PipelineComponentStage.Transform).ToList(),
            InnerEndpoint = components.Single(component => component.Stage == PipelineComponentStage.InnerEndpoint),
            OuterEndpoint = components.Single(component => component.Stage == PipelineComponentStage.OuterEndpoint),
            IsInitialized = initialization.IsInitialized,
            IsInitializing = initialization.IsInitializing,
            IsNotAvailable = initialization.IsNotAvailable,
            InitializationError = initialization.Error
        };
    }

    private static DataChannelExceptionSummaryItem CaptureExceptionSummary(DataChannel channel, DateTime capturedAt, ExceptionWindow? summary)
        => new()
        {
            ChannelId = channel.Id,
            GroupId = channel.Pipe.GroupId,
            RegistrationId = channel.Pipe.InstanceId,
            CapturedAt = capturedAt,
            Summary = summary
        };

    private static DataChannelExceptionSummaryInfo BuildExceptionSummary(DateTime capturedAt, List<DataChannelExceptionSummaryItem> items) => new()
    {
        CapturedAt = capturedAt,
        TotalChannels = items.Count,
        ChannelsWithExceptions = items.Count(item => item.HasExceptions),
        TotalCurrentExceptions = items.Sum(item => (long)item.CurrentExceptionCount),
        TotalHistoricalExceptions = items.Sum(item => item.TotalExceptionCount),
        ChannelSummaries = items
    };

    private async Task<Result<T>> CaptureAsync<T>(string permission, Func<T> capture, string operation, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(permission, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<T>();

        try
        {
            var result = capture();
            cancellationToken.ThrowIfCancellationRequested();
            return Result.Success(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ChannelLookupException exception) { return Result.Failure<T>(exception.Message); }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to {Operation}.", operation);
            return Result.Failure<T>($"Failed to {operation}.");
        }
    }

    private sealed class ChannelLookupException(string message) : Exception(message);
}
