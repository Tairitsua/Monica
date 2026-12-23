using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Exceptions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.Services.Support;
using Monica.Modules;

namespace Monica.JobScheduler.Facades;

/// <summary>
/// Exposes the durable scheduler operational surface to host APIs and the JobScheduler UI.
/// </summary>
/// <remarks>
/// Resolve this facade in the caller's scope. Reads require View, except for the separate ViewSensitive
/// endpoint. Mutations check their own permission against the affected job or owner on every call.
/// The facade never reconstructs scheduler state from events or caches. Every operation delegates to the unified
/// scheduler store, which owns admission, definition, policy, execution, lease, and cancellation atomicity.
/// </remarks>
public sealed partial class JobSchedulerFacade(
    IJobSchedulerStore store,
    IOptions<ModuleJobSchedulerOption> options,
    TimeProvider timeProvider,
    JobSchedulerRuntimeState runtimeState,
    ILogger<JobSchedulerFacade> logger,
    IPermissionAuthorizer authorizer,
    IPermissionCatalog permissions,
    IReadOnlyList<LocalJobDefinition>? localDefinitions = null,
    ITypeActivationPolicy? activation = null)
{
    private const int MAX_PAGE_SIZE = 200;
    private const int EXECUTION_SAMPLE_LIMIT = 2000;
    private const int RECENT_EXECUTION_COUNT = 12;
    private const int OVERVIEW_DEFINITION_LIMIT = 500;
    private const int THROUGHPUT_WINDOW_HOURS = 24;

    /// <summary>
    /// Multiplier applied to <see cref="ModuleJobSchedulerOption.SnapshotSyncInterval"/> to derive the owner
    /// definition-observation freshness threshold. Stale publication evidence does not prove process failure.
    /// </summary>
    private const int OWNER_ONLINE_THRESHOLD_SNAPSHOT_MULTIPLIER = 3;

    private readonly string _schedulerScopeKey = options.Value.SchedulerScopeKey;

    /// <summary>
    /// Captures the serving host's effective configuration, storage identity, local scheduling-plane readiness,
    /// and every owner's durable footprint in the configured scope.
    /// </summary>
    /// <param name="cancellationToken">Cancels snapshot loading.</param>
    /// <returns>A result containing the host-scoped runtime snapshot.</returns>
    public Task<Result<JobSchedulerRuntimeOverview>> GetRuntimeOverviewAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            var option = options.Value;
            var owners = await store.QueryOwnerSummariesAsync(_schedulerScopeKey, cancellationToken);
            var coordination = await store.GetCoordinatorSnapshotAsync(_schedulerScopeKey, cancellationToken);
            return new JobSchedulerRuntimeOverview
            {
                Configuration = new JobSchedulerRuntimeConfiguration
                {
                    SchedulerScopeKey = option.SchedulerScopeKey,
                    OwnerKey = option.GetProjectName(),
                    OwnerKeys = GetLocalOwnerKeys(),
                    WorkerInstanceId = option.WorkerInstanceId,
                    AutonomousWork = option.AutonomousWork,
                    CronTimeZoneId = option.CronTimeZone.Id,
                    SchedulingPollInterval = option.SchedulingPollInterval,
                    WorkerPollInterval = option.WorkerPollInterval,
                    SnapshotSyncInterval = option.SnapshotSyncInterval,
                    CoordinatorLeaseDuration = option.CoordinatorLeaseDuration,
                    MaxConcurrentStoreOperations = option.MaxConcurrentStoreOperations,
                    ReservedLeaseStoreOperations = option.ReservedLeaseStoreOperations,
                    StoreOperationTimeout = option.StoreOperationTimeout,
                    ExecutionLeaseDuration = option.ExecutionLeaseDuration,
                    ExecutionLeaseRenewInterval = option.ExecutionLeaseRenewInterval,
                    ExecutionRetryDelay = option.ExecutionRetryDelay,
                    ExecutionCancellationGracePeriod = option.ExecutionCancellationGracePeriod,
                    WorkerShutdownGracePeriod = option.WorkerShutdownGracePeriod,
                    MaxWorkerExecutionThreads = option.MaxWorkerExecutionThreads,
                    MaxClaimBatchSize = option.MaxClaimBatchSize,
                    MaxRecurringMaterializationsPerCycle = option.MaxRecurringMaterializationsPerCycle,
                    MaxExpiredLeaseRecoveriesPerCycle = option.MaxExpiredLeaseRecoveriesPerCycle,
                    EnableHistoryCleanup = option.EnableHistoryCleanup,
                    HistoryCleanupInterval = option.HistoryCleanupInterval,
                    MaxHistoryDeletionsPerCycle = option.MaxHistoryDeletionsPerCycle,
                    MaxExecutionHistoryEntriesPerExecution = option.MaxExecutionHistoryEntriesPerExecution,
                    MaxExecutionHistoryMessageLength = option.MaxExecutionHistoryMessageLength,
                    MaxRetainedOrphanedExecutions = option.MaxRetainedOrphanedExecutions
                },
                Store = DescribeStore(),
                LocalPlane = new JobSchedulerLocalPlaneSnapshot
                {
                    SchedulingReady = runtimeState.SchedulingReady,
                    WorkerReady = runtimeState.WorkerReady,
                    WorkerAdmissionPaused = runtimeState.WorkerAdmissionPaused,
                    InFlightExecutions = runtimeState.InFlightExecutions,
                    LastOwnerSchedulingWorkAtUtc = runtimeState.LastOwnerSchedulingWorkAtUtc,
                    LastLeaseRecoveryWorkAtUtc = runtimeState.LastLeaseRecoveryWorkAtUtc,
                    LastHistoryCleanupWorkAtUtc = runtimeState.LastHistoryCleanupWorkAtUtc
                },
                Owners = owners,
                Coordination = coordination,
                OwnerOnlineThreshold = option.SnapshotSyncInterval * OWNER_ONLINE_THRESHOLD_SNAPSHOT_MULTIPLIER,
                CapturedAtUtc = timeProvider.GetUtcNow()
            };
        }, "load the scheduler runtime overview", cancellationToken);

    private IReadOnlyList<string> GetLocalOwnerKeys()
    {
        var owners = (localDefinitions ?? [])
            .Select(definition => definition.OwnerKey ?? options.Value.GetProjectName())
            .Concat(activation?.ActiveWorkloadOwners ?? [])
            .Except(activation?.SuspendedWorkloadOwners ?? [], StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        if (activation?.ActiveWorkloadOwners is null && owners.Count == 0)
            owners.Add(options.Value.GetProjectName());
        return owners.Order(StringComparer.Ordinal).ToArray();
    }

    private JobSchedulerStoreInfo DescribeStore() =>
        store is IJobSchedulerStoreDescriptor descriptor
            ? new JobSchedulerStoreInfo { Kind = descriptor.StoreKind, Provider = descriptor.Provider }
            : new JobSchedulerStoreInfo { Kind = store.GetType().Name };

    /// <summary>
    /// Captures persisted definitions, queue state, and recent execution activity for the configured scope.
    /// </summary>
    /// <param name="cancellationToken">Cancels snapshot loading.</param>
    /// <returns>A snapshot with up to 500 definitions, their full retained count, and scope-wide queue counts.</returns>
    public Task<Result<JobSchedulerOverview>> GetOverviewAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            var definitionsTask = store.QueryDefinitionsAsync(
                _schedulerScopeKey,
                new JobDefinitionQuery
                {
                    PageNumber = 1,
                    PageSize = OVERVIEW_DEFINITION_LIMIT,
                    SortField = JobDefinitionSortField.OwnerKey
                },
                cancellationToken);
            var statisticsTask = store.GetExecutionStateStatisticsAsync(
                _schedulerScopeKey,
                cancellationToken: cancellationToken);
            var recentTask = store.QueryExecutionsAsync(
                new JobExecutionQuery
                {
                    SchedulerScopeKey = _schedulerScopeKey,
                    PageNumber = 1,
                    PageSize = RECENT_EXECUTION_COUNT,
                    SortField = JobExecutionSortField.CreatedAtUtc,
                    SortDescending = true
                },
                cancellationToken);
            var throughputTask = store.GetExecutionStateStatisticsAsync(
                _schedulerScopeKey,
                startTimeUtc: timeProvider.GetUtcNow().AddHours(-THROUGHPUT_WINDOW_HOURS),
                cancellationToken: cancellationToken);

            await Task.WhenAll(definitionsTask, statisticsTask, recentTask, throughputTask);
            var definitions = await definitionsTask;
            return new JobSchedulerOverview
            {
                Definitions = definitions.Items,
                TotalDefinitionCount = definitions.TotalCount,
                ExecutionStateCounts = await statisticsTask,
                RecentExecutions = (await recentTask).Items.ConvertAll(item => JobExecutionSummary.From(item)),
                ExecutionsPerHourLast24h = (await throughputTask).Values.Sum(count => (long)count) / (double)THROUGHPUT_WINDOW_HOURS,
                CapturedAtUtc = timeProvider.GetUtcNow()
            };
        }, "load the scheduler overview", cancellationToken);

    /// <summary>
    /// Queries persisted definitions together with their independent operator policies.
    /// </summary>
    public Task<Result<QueryResult<JobDefinition>>> QueryDefinitionsAsync(
        JobDefinitionQuery query,
        CancellationToken cancellationToken = default)
    {
        var bounded = BoundDefinitionQuery(query);
        return ExecuteAsync(
            () => store.QueryDefinitionsAsync(_schedulerScopeKey, bounded, cancellationToken),
            "query job definitions",
            cancellationToken);
    }

    /// <summary>
    /// Queries definitions together with recurring, latest-execution, and active-queue operational signals.
    /// </summary>
    /// <param name="query">Definition filters and page bounds.</param>
    /// <param name="cancellationToken">Cancels the read operation.</param>
    /// <returns>A result containing the bounded operational page.</returns>
    public Task<Result<QueryResult<JobOperationalSummary>>> QueryOperationalSummariesAsync(
        JobDefinitionQuery query,
        CancellationToken cancellationToken = default)
    {
        var bounded = BoundDefinitionQuery(query);
        return ExecuteAsync(
            () => store.QueryOperationalSummariesAsync(_schedulerScopeKey, bounded, cancellationToken),
            "query job operational summaries",
            cancellationToken);
    }

    /// <summary>
    /// Gets the operational projection for one exact job definition.
    /// </summary>
    /// <param name="jobId">The definition identity.</param>
    /// <param name="cancellationToken">Cancels the read operation.</param>
    /// <returns>A result containing the projection, or <see langword="null"/> when the identity is unknown.</returns>
    public Task<Result<JobOperationalSummary?>> GetOperationalSummaryAsync(
        JobId jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            () => store.GetOperationalSummaryAsync(_schedulerScopeKey, jobId, cancellationToken),
            "load a job operational summary",
            cancellationToken);

    /// <summary>
    /// Gets one definition by its exact identity.
    /// </summary>
    public Task<Result<JobDefinition?>> GetDefinitionAsync(
        JobId jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            () => store.GetDefinitionAsync(_schedulerScopeKey, jobId.OwnerKey, jobId.JobKey, cancellationToken),
            "load a job definition",
            cancellationToken);

    /// <summary>
    /// Replaces only operator-owned policy fields using optimistic concurrency.
    /// </summary>
    public Task<Result<JobPolicy>> UpdatePolicyAsync(
        string ownerKey,
        string jobKey,
        JobPolicyChange change,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            () => store.UpdatePolicyAsync(_schedulerScopeKey, ownerKey, jobKey, change, cancellationToken),
            "update job policy", cancellationToken, JobSchedulerPermissions.UpdatePolicy,
            new(_schedulerScopeKey, ownerKey, jobKey));

    /// <summary>
    /// Replaces policies for a bounded set of jobs and returns an ordered result for every item.
    /// </summary>
    /// <remarks>
    /// Each item retains the store's optimistic concurrency boundary. A validation or concurrency failure does not
    /// roll back successful items. Denied items are skipped. When every item is denied, the response
    /// carries a failure status and retains the ordered report in Data.
    /// </remarks>
    /// <param name="request">The bounded ordered set of complete policy replacements.</param>
    /// <param name="cancellationToken">Cancels the batch between items.</param>
    /// <returns>A result containing one ordered success or failure outcome per item.</returns>
    public Task<Result<JobPolicyBatchUpdateResult>> UpdatePoliciesAsync(
        JobPolicyBatchUpdateRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteResultAsync(
            () => UpdatePoliciesCoreAsync(request, cancellationToken),
            "update job policies",
            cancellationToken);

    /// <summary>
    /// Admits one execution for a present definition through the durable queue.
    /// </summary>
    public Task<Result<JobExecutionSummary>> TriggerAsync(
        JobTriggerRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var enqueueRequest = new JobEnqueueRequest
        {
            SchedulerScopeKey = _schedulerScopeKey,
            OwnerKey = request.OwnerKey,
            JobKey = request.JobKey,
            InstanceId = string.IsNullOrWhiteSpace(request.InstanceId)
                ? Guid.CreateVersion7().ToString("D")
                : request.InstanceId,
            JobArgs = request.JobArgs,
            AvailableAtUtc = request.AvailableAtUtc,
            EnqueueReason = "Operator-triggered execution admitted"
        };
        return ExecuteAsync(
            async () => JobExecutionSummary.From(await store.EnqueueAsync(enqueueRequest, cancellationToken)),
            "trigger a job execution", cancellationToken, JobSchedulerPermissions.Trigger,
            new(_schedulerScopeKey, enqueueRequest.OwnerKey, enqueueRequest.JobKey));
    }

    /// <summary>
    /// Queues one immediate execution of a recurring job without changing its recurring schedule cursor.
    /// A paused schedule remains eligible for this explicit operator action.
    /// </summary>
    public Task<Result<JobExecutionSummary>> RunRecurringNowAsync(
        JobRecurringRunNowRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var command = new JobRecurringRunNowCommand
        {
            SchedulerScopeKey = _schedulerScopeKey,
            OwnerKey = request.OwnerKey,
            JobKey = request.JobKey,
            InstanceId = string.IsNullOrWhiteSpace(request.InstanceId)
                ? Guid.CreateVersion7().ToString("D")
                : request.InstanceId
        };
        return ExecuteAsync(
            async () => JobExecutionSummary.From(await store.RunRecurringNowAsync(command, cancellationToken)),
            "run a recurring job immediately", cancellationToken, JobSchedulerPermissions.Trigger,
            new(_schedulerScopeKey, command.OwnerKey, command.JobKey));
    }

    /// <summary>
    /// Queries durable executions through a bounded page. The configured scheduler scope always overrides caller data.
    /// </summary>
    public Task<Result<QueryResult<JobExecutionSummary>>> QueryExecutionsAsync(
        JobExecutionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var bounded = query with
        {
            SchedulerScopeKey = _schedulerScopeKey,
            PageNumber = Math.Max(1, query.PageNumber),
            PageSize = Math.Clamp(query.PageSize, 1, MAX_PAGE_SIZE)
        };
        return ExecuteAsync(
            () => QueryExecutionSummariesAsync(bounded, cancellationToken),
            "query job executions",
            cancellationToken);
    }

    /// <summary>
    /// Gets the newest 2,000 matching executions and their total count for a diagnostic timeline.
    /// </summary>
    /// <remarks>
    /// Preserves identity, state, search and time filters, but replaces scope, ordering and pagination.
    /// One bounded store query avoids repeated counts and shifting offsets across sample pages.
    /// Returned records omit audit history; fewer records than TotalCount means the sample is truncated.
    /// </remarks>
    public Task<Result<QueryResult<JobExecutionSummary>>> GetExecutionSampleAsync(
        JobExecutionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var bounded = query with
        {
            SchedulerScopeKey = _schedulerScopeKey,
            PageNumber = 1,
            PageSize = EXECUTION_SAMPLE_LIMIT,
            SortField = JobExecutionSortField.CreatedAtUtc,
            SortDescending = true
        };
        return ExecuteAsync(
            () => QueryExecutionSummariesAsync(bounded, cancellationToken),
            "load the job execution sample",
            cancellationToken);
    }

    /// <summary>
    /// Gets bounded execution analytics for the configured scheduler scope.
    /// </summary>
    /// <param name="query">The required time range, interval, optional owner and job filters, and ranking bounds.</param>
    /// <param name="cancellationToken">Cancels analytics loading.</param>
    /// <returns>A result containing cohort, outcome, duration, trend, ranking, and slow-attempt analytics.</returns>
    public Task<Result<JobExecutionAnalyticsSnapshot>> GetExecutionAnalyticsAsync(
        JobExecutionAnalyticsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ExecuteAsync(
            () => store.GetExecutionAnalyticsAsync(_schedulerScopeKey, query, cancellationToken),
            "load job execution analytics",
            cancellationToken);
    }

    /// <summary>Gets exact retained ledger distribution for the configured scope, independently of pagination and state selection.</summary>
    /// <param name="query">Ledger identity, search and creation or completion bounds; caller scope is always replaced.</param>
    /// <param name="bucketCount">Number of intervals, from 1 through 200; defaults to 48.</param>
    /// <param name="cancellationToken">Cancels the aggregate read.</param>
    public Task<Result<JobExecutionDistribution>> GetExecutionDistributionAsync(JobExecutionQuery query, int bucketCount = 48,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var bounded = query with { SchedulerScopeKey = _schedulerScopeKey, States = null, PageNumber = 1, PageSize = 1 };
        return ExecuteAsync(() => store.GetExecutionDistributionAsync(bounded, bucketCount, cancellationToken),
            "load execution distribution", cancellationToken);
    }

    private static JobDefinitionQuery BoundDefinitionQuery(JobDefinitionQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query with
        {
            PageNumber = Math.Max(1, query.PageNumber),
            PageSize = Math.Clamp(query.PageSize, 1, MAX_PAGE_SIZE)
        };
    }

    private async Task<QueryResult<JobExecutionSummary>> QueryExecutionSummariesAsync(
        JobExecutionQuery query, CancellationToken cancellationToken)
    {
        var page = await store.QueryExecutionsAsync(query, cancellationToken);
        return new(page.Items.ConvertAll(item => JobExecutionSummary.From(item)), page.TotalCount);
    }

    private async Task<Result<JobPolicyBatchUpdateResult>> UpdatePoliciesCoreAsync(
        JobPolicyBatchUpdateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Items);
        if (request.Items.Count is < 1 or > JobPolicyBatchUpdateRequest.MAX_ITEM_COUNT)
            throw new ArgumentOutOfRangeException(nameof(request),
                $"A policy batch must contain between 1 and {JobPolicyBatchUpdateRequest.MAX_ITEM_COUNT} items.");

        var results = new List<JobPolicyBatchUpdateItemResult>(request.Items.Count);
        foreach (var item in request.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(item);
            var result = await UpdatePolicyAsync(item.OwnerKey, item.JobKey, item.ToChange(), cancellationToken);
            results.Add(new JobPolicyBatchUpdateItemResult
            {
                OwnerKey = item.OwnerKey,
                JobKey = item.JobKey,
                Policy = result.Data,
                Error = result.Message,
                FailureStatus = result.IsFailure() ? result.Status : null
            });
        }

        var report = new JobPolicyBatchUpdateResult { Items = results };
        return results.All(item => item.FailureStatus is ResultStatus.Unauthorized or ResultStatus.Forbidden)
            ? Result.Failure(results[0].Error!, results[0].FailureStatus!.Value).WithData(report)
            : Result.Success(report);
    }

    /// <summary>Gets execution metadata and the retained state trajectory without arguments or messages.</summary>
    public Task<Result<JobExecutionSummary?>> GetExecutionAsync(
        string instanceId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            var execution = await store.GetExecutionAsync(_schedulerScopeKey, instanceId, cancellationToken);
            return execution is null ? null : JobExecutionSummary.From(execution, includeHistory: true);
        }, "load a job execution", cancellationToken);

    /// <summary>Reads arguments and diagnostic messages with ViewSensitive on the stored execution's job.</summary>
    public Task<Result<JobExecutionSensitiveDetail>> GetExecutionSensitiveDetailAsync(
        string instanceId, CancellationToken ct = default) =>
        ExecuteForExecutionAsync(instanceId, JobSchedulerPermissions.ViewSensitive,
            execution => Task.FromResult(new JobExecutionSensitiveDetail(execution.InstanceId, execution.JobArgs, execution.History)),
            "load sensitive execution details", ct);

    /// <summary>Cancels queued work or requests cancellation from the current worker with Cancel on the stored job.</summary>
    public Task<Result<JobCancellationSummary>> CancelExecutionAsync(
        string instanceId, string? reason = null, CancellationToken cancellationToken = default) =>
        ExecuteForExecutionAsync(instanceId, JobSchedulerPermissions.Cancel, async execution =>
        {
            var result = await store.RequestCancellationAsync(_schedulerScopeKey, execution.InstanceId,
                reason ?? "Cancellation requested by an operator", cancellationToken);
            return new JobCancellationSummary(result.Status,
                result.Execution is null ? null : JobExecutionSummary.From(result.Execution));
        }, "cancel a job execution", cancellationToken);

    private Task<Result<T>> ExecuteForExecutionAsync<T>(string instanceId, string permission,
        Func<JobExecutionInstance, Task<T>> action, string operation, CancellationToken ct) =>
        ExecuteResultAsync(async () =>
        {
            var required = permissions.GetPolicy(permission).EffectiveResourceMode == PermissionResourceMode.Required;
            if (!required)
            {
                var coarse = await authorizer.AuthorizeAsync(permission, ct: ct);
                if (!coarse.IsAllowed) return coarse.ToFailure<T>();
            }

            var execution = await store.GetExecutionAsync(_schedulerScopeKey, instanceId, ct);
            if (execution is not null)
            {
                var resource = new JobAuthorizationResource(_schedulerScopeKey, execution.Template.OwnerKey, execution.Template.JobKey);
                var decision = await authorizer.AuthorizeAsync(permission, resource, ct);
                if (decision.IsAllowed) return Result.Success(await action(execution));
                if (!required) return decision.ToFailure<T>();
            }

            // A resource-bound lookup must not distinguish an unknown ID from an inaccessible job, even anonymously.
            return required
                ? Result.Failure<T>("Access denied.", ResultStatus.Forbidden)
                : Result.Failure<T>("Execution not found.", ResultStatus.NotFound);
        }, operation, ct);

    private Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action, string operation, CancellationToken cancellationToken,
        string permission = JobSchedulerPermissions.View, JobAuthorizationResource? resource = null) =>
        ExecuteResultAsync(async () =>
        {
            var decision = await authorizer.AuthorizeAsync(permission, resource, cancellationToken);
            return decision.IsAllowed ? Result.Success(await action()) : decision.ToFailure<T>();
        }, operation, cancellationToken);

    private async Task<Result<T>> ExecuteResultAsync<T>(
        Func<Task<Result<T>>> action, string operation, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var status = exception switch
            {
                JobPolicyConcurrencyException => ResultStatus.Conflict,
                JobDefinitionNotFoundException => ResultStatus.NotFound,
                ArgumentException or ManualMaintenanceException => ResultStatus.BadRequest,
                _ => ResultStatus.InternalError
            };
            if (status == ResultStatus.InternalError)
            {
                logger.LogError(exception, "Failed to {SchedulerOperation}.", operation);
                return Result.Failure<T>($"Failed to {operation}.", status);
            }

            logger.LogWarning(exception, "Cannot {SchedulerOperation}.", operation);
            return Result.Failure<T>(exception.Message, status);
        }
    }
}
