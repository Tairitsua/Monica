using Monica.Core.Skills.Annotations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Results;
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
[SkillSource("jobs")]
public sealed partial class JobSchedulerFacade
{
    private const int MAX_PAGE_SIZE = 200;
    private const int EXECUTION_SAMPLE_LIMIT = 2000;
    private const int OVERVIEW_DEFINITION_LIMIT = 500;
    private const string EXECUTION_CODES =
        " Numeric state values are 0=Queued, 1=Running, 2=Succeeded, 3=Failed, 4=Cancelled, 5=Skipped." +
        " Numeric origin values are 0=Triggered, 1=RecurringSchedule, 2=RecurringRunNow.";

    private readonly IJobSchedulerStore _store;
    private readonly ModuleJobSchedulerOption _options;
    private readonly TimeProvider _timeProvider;
    private readonly JobSchedulerRuntimeState _runtimeState;
    private readonly ILogger<JobSchedulerFacade> _logger;
    private readonly IPermissionAuthorizer _authorizer;
    private readonly IPermissionCatalog _permissions;
    private readonly IReadOnlyList<JobOwnerSnapshot>? _localOwners;
    private readonly string _schedulerScopeKey;

    internal JobSchedulerFacade(
        IJobSchedulerStore store,
        IOptions<ModuleJobSchedulerOption> options,
        TimeProvider timeProvider,
        JobSchedulerRuntimeState runtimeState,
        ILogger<JobSchedulerFacade> logger,
        IPermissionAuthorizer authorizer,
        IPermissionCatalog permissions,
        IReadOnlyList<JobOwnerSnapshot>? localOwners = null)
    {
        _store = store;
        _options = options.Value;
        _timeProvider = timeProvider;
        _runtimeState = runtimeState;
        _logger = logger;
        _authorizer = authorizer;
        _permissions = permissions;
        _localOwners = localOwners;
        _schedulerScopeKey = _options.SchedulerScopeKey;
    }

    /// <summary>
    /// Captures the serving host's effective configuration, storage identity, local scheduling-plane readiness,
    /// and every owner's durable footprint in the configured scope.
    /// </summary>
    /// <param name="cancellationToken">Cancels snapshot loading.</param>
    /// <returns>A result containing the host-scoped runtime snapshot.</returns>
    [SkillTool(Permission = JobSchedulerPermissions.View)]
    public Task<Result<JobSchedulerRuntimeOverview>> GetRuntimeOverviewAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            var option = _options;
            var owners = await _store.QueryOwnerSummariesAsync(_schedulerScopeKey, cancellationToken);
            var coordination = await _store.GetCoordinatorSnapshotAsync(_schedulerScopeKey, cancellationToken);
            return new JobSchedulerRuntimeOverview
            {
                Configuration = new JobSchedulerRuntimeConfiguration
                {
                    SchedulerScopeKey = option.SchedulerScopeKey,
                    OwnerKey = option.GetProjectName(),
                    OwnerKeys = _localOwners?.Select(static owner => owner.OwnerKey).ToArray() ?? [option.GetProjectName()],
                    WorkerInstanceId = option.WorkerInstanceId,
                    AutonomousWork = option.AutonomousWork,
                    CronTimeZoneId = option.CronTimeZone.Id,
                    SchedulingPollInterval = option.SchedulingPollInterval,
                    WorkerPollInterval = option.WorkerPollInterval,
                    CoordinatorLeaseDuration = option.CoordinatorLeaseDuration,
                    PublicationRevision = option.PublicationRevision,
                    MaxConcurrentStoreOperations = option.MaxConcurrentStoreOperations,
                    ReservedLeaseStoreOperations = option.ReservedLeaseStoreOperations,
                    StoreOperationTimeout = option.StoreOperationTimeout,
                    ExecutionLeaseDuration = option.ExecutionLeaseDuration,
                    ExecutionLeaseRenewInterval = option.ExecutionLeaseRenewInterval,
                    ExecutionRetryDelay = option.ExecutionRetryDelay,
                    WorkerConcurrency = option.WorkerConcurrency,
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
                    SchedulingReady = _runtimeState.SchedulingReady,
                    WorkerReady = _runtimeState.WorkerReady,
                    BlockedSlots = _runtimeState.BlockedSlots,
                    InFlightExecutions = _runtimeState.InFlightExecutions,
                    LastOwnerSchedulingWorkAtUtc = _runtimeState.LastOwnerSchedulingWorkAtUtc,
                    LastLeaseRecoveryWorkAtUtc = _runtimeState.LastLeaseRecoveryWorkAtUtc,
                    LastHistoryCleanupWorkAtUtc = _runtimeState.LastHistoryCleanupWorkAtUtc
                },
                Owners = owners,
                Coordination = coordination,
                CapturedAtUtc = _timeProvider.GetUtcNow()
            };
        }, "load the scheduler runtime overview", cancellationToken);

    private JobSchedulerStoreInfo DescribeStore() =>
        _store is IJobSchedulerStoreDescriptor descriptor
            ? new JobSchedulerStoreInfo { Kind = descriptor.StoreKind, Provider = descriptor.Provider }
            : new JobSchedulerStoreInfo { Kind = _store.GetType().Name };

    /// <summary>
    /// Captures persisted definitions and active queue counts for the configured scope.
    /// </summary>
    /// <param name="cancellationToken">Cancels snapshot loading.</param>
    /// <returns>A snapshot with up to 500 definitions, their full retained count, and scope-wide queue counts.</returns>
    public Task<Result<JobSchedulerOverview>> GetOverviewAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            var definitionsTask = _store.QueryDefinitionsAsync(
                _schedulerScopeKey,
                new JobDefinitionQuery
                {
                    PageNumber = 1,
                    PageSize = OVERVIEW_DEFINITION_LIMIT,
                    SortField = JobDefinitionSortField.OwnerKey
                },
                cancellationToken);
            var queueTask = _store.GetQueueCountsAsync(_schedulerScopeKey, cancellationToken);
            await Task.WhenAll(definitionsTask, queueTask);
            var definitions = await definitionsTask;
            return new JobSchedulerOverview
            {
                Definitions = definitions.Items,
                TotalDefinitionCount = definitions.TotalCount,
                Queue = await queueTask,
                CapturedAtUtc = _timeProvider.GetUtcNow()
            };
        }, "load the scheduler overview", cancellationToken);

    /// <summary>
    /// Queries persisted definitions together with their independent operator policies.
    /// </summary>
    [SkillTool(Permission = JobSchedulerPermissions.View)]
    public Task<Result<QueryResult<JobDefinition>>> QueryDefinitionsAsync(
        JobDefinitionQuery query,
        CancellationToken cancellationToken = default)
    {
        var bounded = BoundDefinitionQuery(query);
        return ExecuteAsync(
            () => _store.QueryDefinitionsAsync(_schedulerScopeKey, bounded, cancellationToken),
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
            () => _store.QueryOperationalSummariesAsync(_schedulerScopeKey, bounded, cancellationToken),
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
            () => _store.GetOperationalSummaryAsync(_schedulerScopeKey, jobId, cancellationToken),
            "load a job operational summary",
            cancellationToken);

    /// <summary>
    /// Gets one definition by its exact identity.
    /// </summary>
    [SkillTool(Permission = JobSchedulerPermissions.View)]
    public Task<Result<JobDefinition?>> GetDefinitionAsync(
        JobId jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            () => _store.GetDefinitionAsync(_schedulerScopeKey, jobId.OwnerKey, jobId.JobKey, cancellationToken),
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
            async () =>
            {
                var policy = await _store.UpdatePolicyAsync(_schedulerScopeKey, ownerKey, jobKey, change, cancellationToken);
                _runtimeState.WakeScheduler();
                _runtimeState.WakeWorker();
                return policy;
            },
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
    [SkillTool(Permission = JobSchedulerPermissions.Trigger,
        Description = "Queue one execution for an existing job definition. Admission does not imply completion." + EXECUTION_CODES)]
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
            async () =>
            {
                var execution = await _store.EnqueueAsync(enqueueRequest, cancellationToken);
                _runtimeState.WakeWorker();
                return JobExecutionSummary.From(execution);
            },
            "trigger a job execution", cancellationToken, JobSchedulerPermissions.Trigger,
            new(_schedulerScopeKey, enqueueRequest.OwnerKey, enqueueRequest.JobKey));
    }

    /// <summary>
    /// Queues one immediate execution of a recurring job without changing its recurring schedule cursor.
    /// A paused schedule remains eligible for this explicit operator action.
    /// </summary>
    [SkillTool(Permission = JobSchedulerPermissions.Trigger,
        Description = "Queue one immediate run of a recurring job, even if paused, without advancing its schedule." + EXECUTION_CODES)]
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
            async () =>
            {
                var execution = await _store.RunRecurringNowAsync(command, cancellationToken);
                _runtimeState.WakeWorker();
                return JobExecutionSummary.From(execution);
            },
            "run a recurring job immediately", cancellationToken, JobSchedulerPermissions.Trigger,
            new(_schedulerScopeKey, command.OwnerKey, command.JobKey));
    }

    /// <summary>
    /// Queries durable executions through a bounded page. The configured scheduler scope always overrides caller data.
    /// </summary>
    [SkillTool(Permission = JobSchedulerPermissions.View,
        Description = "Query a bounded page of executions in the configured scheduler scope. Identify each record by instanceId." + EXECUTION_CODES)]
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
            () => _store.QueryExecutionsAsync(bounded, cancellationToken),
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
            () => _store.QueryExecutionsAsync(bounded, cancellationToken),
            "load the job execution sample",
            cancellationToken);
    }

    /// <summary>
    /// Gets bounded execution analytics for the configured scheduler scope.
    /// </summary>
    /// <param name="query">The required time range, interval, optional owner and job filters, and ranking bounds.</param>
    /// <param name="cancellationToken">Cancels analytics loading.</param>
    /// <returns>A result containing cohort, outcome, duration, trend, ranking, and slow-attempt analytics.</returns>
    [SkillTool(Permission = JobSchedulerPermissions.View)]
    public Task<Result<JobExecutionAnalyticsSnapshot>> GetExecutionAnalyticsAsync(
        JobExecutionAnalyticsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ExecuteAsync(
            () => _store.GetExecutionAnalyticsAsync(_schedulerScopeKey, query, cancellationToken),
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
        return ExecuteAsync(() => _store.GetExecutionDistributionAsync(bounded, bucketCount, cancellationToken),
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
    [SkillTool(Permission = JobSchedulerPermissions.View,
        Description = "Read the exact instanceId and its retained state history without arguments or messages." + EXECUTION_CODES)]
    public Task<Result<JobExecutionSummary?>> GetExecutionAsync(
        string instanceId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            var execution = await _store.GetExecutionAsync(_schedulerScopeKey, instanceId, cancellationToken);
            return execution is null ? null : JobExecutionSummary.From(execution, includeHistory: true);
        }, "load a job execution", cancellationToken);

    /// <summary>Reads arguments and diagnostic messages with ViewSensitive on the stored execution's job.</summary>
    public Task<Result<JobExecutionSensitiveDetail>> GetExecutionSensitiveDetailAsync(
        string instanceId, CancellationToken ct = default) =>
        ExecuteForExecutionAsync(instanceId, JobSchedulerPermissions.ViewSensitive,
            execution => Task.FromResult(new JobExecutionSensitiveDetail(execution.InstanceId, execution.JobArgs, execution.History)),
            "load sensitive execution details", ct);

    /// <summary>Cancels queued work or requests cancellation from the current worker with Cancel on the stored job.</summary>
    [SkillTool(Permission = JobSchedulerPermissions.Cancel)]
    public Task<Result<JobCancellationSummary>> CancelExecutionAsync(
        string instanceId, string? reason = null, CancellationToken cancellationToken = default) =>
        ExecuteForExecutionAsync(instanceId, JobSchedulerPermissions.Cancel, async execution =>
        {
            var result = await _store.RequestCancellationAsync(_schedulerScopeKey, execution.InstanceId,
                reason ?? "Cancellation requested by an operator", cancellationToken);
            return new JobCancellationSummary(result.Status,
                result.Execution is null ? null : JobExecutionSummary.From(result.Execution));
        }, "cancel a job execution", cancellationToken);

    private Task<Result<T>> ExecuteForExecutionAsync<T>(string instanceId, string permission,
        Func<JobExecutionInstance, Task<T>> action, string operation, CancellationToken ct) =>
        ExecuteResultAsync(async () =>
        {
            var required = _permissions.GetPolicy(permission).EffectiveResourceMode == PermissionResourceMode.Required;
            if (!required)
            {
                var coarse = await _authorizer.AuthorizeAsync(permission, ct: ct);
                if (!coarse.IsAllowed) return coarse.ToFailure<T>();
            }

            var execution = await _store.GetExecutionAsync(_schedulerScopeKey, instanceId, ct);
            if (execution is not null)
            {
                var resource = new JobAuthorizationResource(_schedulerScopeKey, execution.Template.OwnerKey, execution.Template.JobKey);
                var decision = await _authorizer.AuthorizeAsync(permission, resource, ct);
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
            var decision = await _authorizer.AuthorizeAsync(permission, resource, cancellationToken);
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
                _logger.LogError(exception, "Failed to {SchedulerOperation}.", operation);
                return Result.Failure<T>($"Failed to {operation}.", status);
            }

            _logger.LogWarning(exception, "Cannot {SchedulerOperation}.", operation);
            return Result.Failure<T>(exception.Message, status);
        }
    }
}
