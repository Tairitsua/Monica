using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Monica.JobScheduler.EfCore.Entities;
using Monica.JobScheduler.Exceptions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.EfCore;

public sealed partial class EfCoreJobSchedulerStore
{
    private const string INITIAL_AVAILABILITY_PROPERTY = "initialAvailableAtUtc";

    /// <inheritdoc />
    public Task<JobExecutionInstance> EnqueueAsync(
        JobEnqueueRequest request,
        CancellationToken cancellationToken = default)
    {
        var admission = JobExecutionAdmission.Triggered(request);
        return WriteJobAsync(request.SchedulerScopeKey, request.OwnerKey, request.JobKey,
            (context, definition, token) => EnqueueAsync(context, admission, definition, token), cancellationToken);
    }

    /// <inheritdoc />
    public Task<JobExecutionInstance> RunRecurringNowAsync(
        JobRecurringRunNowCommand command,
        CancellationToken cancellationToken = default)
    {
        var admission = JobExecutionAdmission.RunNow(command);
        return WriteJobAsync(command.SchedulerScopeKey, command.OwnerKey, command.JobKey,
            (context, definition, token) => EnqueueAsync(context, admission, definition, token), cancellationToken);
    }

    /// <inheritdoc />
    public Task<JobExecutionInstance?> GetExecutionAsync(
        string schedulerScopeKey,
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ValidateIdentity(instanceId, nameof(instanceId));
        return ReadAsync(async (dbContext, token) =>
        {
            var entity = await dbContext.Executions.AsNoTracking().Include(item => item.History)
                .SingleOrDefaultAsync(item => item.SchedulerScopeKey == schedulerScopeKey && item.InstanceId == instanceId, token);
            return entity is null ? null : ToExecutionDetail(entity);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<QueryResult<JobExecutionSummary>> QueryExecutionsAsync(
        JobExecutionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        return ReadAsync(async (dbContext, token) =>
        {
            var filtered = FilterExecutions(dbContext, query);

            var ordered = query.SortField switch
            {
                JobExecutionSortField.CreatedAtUtc => query.SortDescending
                    ? filtered.OrderByDescending(item => item.CreatedAtUtcTicks).ThenByDescending(item => item.InstanceId)
                    : filtered.OrderBy(item => item.CreatedAtUtcTicks).ThenBy(item => item.InstanceId),
                JobExecutionSortField.AvailableAtUtc => query.SortDescending
                    ? filtered.OrderByDescending(item => item.AvailableAtUtcTicks).ThenByDescending(item => item.InstanceId)
                    : filtered.OrderBy(item => item.AvailableAtUtcTicks).ThenBy(item => item.InstanceId),
                JobExecutionSortField.StartedAtUtc => query.SortDescending
                    ? filtered.OrderByDescending(item => item.StartedAtUtcTicks).ThenByDescending(item => item.InstanceId)
                    : filtered.OrderBy(item => item.StartedAtUtcTicks).ThenBy(item => item.InstanceId),
                JobExecutionSortField.CompletedAtUtc => query.SortDescending
                    ? filtered.OrderByDescending(item => item.CompletedAtUtcTicks).ThenByDescending(item => item.InstanceId)
                    : filtered.OrderBy(item => item.CompletedAtUtcTicks).ThenBy(item => item.InstanceId),
                _ => throw new ArgumentOutOfRangeException(nameof(query), query.SortField, "Unsupported sort field.")
            };
            return await ReadPageAsync(ordered.Select(ExecutionSummary), query.PageNumber, query.PageSize, token);
        }, cancellationToken);
    }

    private static readonly Expression<Func<JobExecutionEntity, JobExecutionSummary>> ExecutionSummary = e => new JobExecutionSummary
    {
        InstanceId = e.InstanceId,
        Template = Deserialize<JobExecutionTemplate>(e.TemplateJson),
        Origin = e.Origin,
        RecurringOccurrenceUtc = FromTicks(e.RecurringOccurrenceUtcTicks),
        SkipReason = e.SkipReason,
        AvailableAtUtc = FromTicks(e.AvailableAtUtcTicks),
        State = e.State,
        CreatedAtUtc = FromTicks(e.CreatedAtUtcTicks),
        StartedAtUtc = FromTicks(e.StartedAtUtcTicks),
        CompletedAtUtc = FromTicks(e.CompletedAtUtcTicks),
        ExecutionAttempt = e.ExecutionAttempt,
        RetryAttempt = e.RetryAttempt,
        LeaseLossCount = e.LeaseLossCount,
        RunningWorkerInstanceId = e.RunningWorkerInstanceId,
        LeaseExpiresAtUtc = FromTicks(e.LeaseExpiresAtUtcTicks),
        CancellationRequestedAtUtc = FromTicks(e.CancellationRequestedAtUtcTicks)
    };

    /// <inheritdoc />
    public Task<JobQueueCounts> GetQueueCountsAsync(string schedulerScopeKey, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        return ReadAsync(async (context, token) =>
        {
            var counts = await context.Executions.AsNoTracking()
                .Where(row => row.SchedulerScopeKey == schedulerScopeKey
                    && (row.State == JobExecutionState.Queued || row.State == JobExecutionState.Running))
                .GroupBy(row => row.State)
                .Select(group => new { State = group.Key, Count = group.Count() })
                .ToDictionaryAsync(row => row.State, row => row.Count, token);
            return new JobQueueCounts(counts.GetValueOrDefault(JobExecutionState.Queued),
                counts.GetValueOrDefault(JobExecutionState.Running));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JobExecutionLease>> ClaimAsync(
        JobClaimRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return ClaimCoreAsync(request, cancellationToken);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Scope, string Owner), string> _claimPositions = new();

    private async Task<IReadOnlyList<JobExecutionLease>> ClaimCoreAsync(
        JobClaimRequest request,
        CancellationToken cancellationToken)
    {
        using var deadline = StartDeadline(cancellationToken, _operationTimeout);
        if (!request.HasCapacityHint && !(await GetClaimableOwnersAsync(request.SchedulerScopeKey,
                [request.OwnerKey], deadline.Token)).Contains(request.OwnerKey)) return [];

        var leases = new List<JobExecutionLease>(request.MaxCount);
        var positionKey = (request.SchedulerScopeKey, request.OwnerKey);
        _claimPositions.TryGetValue(positionKey, out var afterJob);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (leases.Count < request.MaxCount && visited.Count < request.GetCandidateBudget())
            {
                var (jobKey, batch) = await WriteAsync<(string?, IReadOnlyList<JobExecutionLease>)>(async (context, token) =>
                {
                    var job = await LockClaimJobAsync(context, request, afterJob ?? string.Empty, visited, token);
                    if (job is null) return (null, []);
                    var candidates = await LockQueuedAsync(context, job, request, request.MaxCount - leases.Count, token);
                    if (candidates.Count == 0) return (job.JobKey, []);

                    var now = await GetUtcNowAsync(context, token);
                    var nowTicks = ToTicks(now);
                    var claimed = new List<JobExecutionLease>(candidates.Count);
                    foreach (var execution in candidates)
                    {
                        var template = Deserialize<JobExecutionTemplate>(execution.TemplateJson);
                        if (!request.Accepts(template)) continue;
                        execution.TimeoutObservedAtUtcTicks = null;
                        execution.State = JobExecutionState.Running;
                        execution.StartedAtUtcTicks = nowTicks;
                        execution.CompletedAtUtcTicks = null;
                        execution.ExecutionAttempt++;
                        execution.RunningWorkerInstanceId = request.WorkerInstanceId;
                        execution.ExecutionLeaseToken = NewToken();
                        execution.LeaseExpiresAtUtcTicks = ToTicks(now.Add(request.LeaseDuration));
                        execution.CancellationRequestedAtUtcTicks = null;
                        AddHistory(execution, now, JobExecutionHistoryKind.StateTransition,
                            $"Claimed by worker '{request.WorkerInstanceId}'", request.WorkerInstanceId,
                            JobExecutionState.Queued, JobExecutionState.Running);
                        claimed.Add(new JobExecutionLease
                        {
                            GrantedAtUtc = now,
                            Execution = ToExecution(execution, template),
                            LeaseKey = new JobLeaseKey
                            {
                                SchedulerScopeKey = execution.SchedulerScopeKey,
                                InstanceId = execution.InstanceId,
                                WorkerInstanceId = request.WorkerInstanceId,
                                LeaseToken = execution.ExecutionLeaseToken
                            }
                        });
                    }
                    return (job.JobKey, claimed);
                }, cancellationToken, requestDeadline: deadline.Token);

                if (jobKey is null) break;
                // Only a committed claim can advance the round-robin position, including across transaction retries.
                visited.Add(jobKey);
                _claimPositions[positionKey] = afterJob = jobKey;
                leases.AddRange(batch);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested
                                                  && !cancellationToken.IsCancellationRequested && leases.Count > 0)
        {
            // Earlier batches are confirmed commits and can still be supervised. Never include the interrupted
            // batch: an unknown commit is left for lease recovery. Caller cancellation still aborts delivery.
        }
        return leases;
    }

    /// <inheritdoc />
    public Task<JobLeaseRenewalResult> RenewLeaseAsync(
        JobLeaseKey leaseKey,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default,
        bool timeoutObserved = false)
    {
        ArgumentNullException.ThrowIfNull(leaseKey);
        leaseKey.Validate();
        ValidatePositiveDuration(leaseDuration, nameof(leaseDuration));
        return WriteAsync(async (dbContext, token) =>
        {
            var lockedExecution = await LockExecutionAsync(dbContext, leaseKey.SchedulerScopeKey, leaseKey.InstanceId, token);
            var now = await GetUtcNowAsync(dbContext, token);
            var execution = MatchCurrentExecutionLease(lockedExecution, leaseKey, now);
            if (execution is null)
            {
                return new JobLeaseRenewalResult { Status = JobLeaseRenewalStatus.Lost };
            }

            var expiryTicks = ToTicks(now.Add(leaseDuration));
            execution.LeaseExpiresAtUtcTicks = expiryTicks;
            if (timeoutObserved) execution.TimeoutObservedAtUtcTicks ??= ToTicks(now);
            return new JobLeaseRenewalResult
            {
                Status = execution.CancellationRequestedAtUtcTicks.HasValue
                    ? JobLeaseRenewalStatus.CancellationRequested : JobLeaseRenewalStatus.Active,
                GrantedAtUtc = now,
                LeaseExpiresAtUtc = FromTicks(expiryTicks)
            };
        }, cancellationToken, nativeStatement: (context, token) =>
            RenewLeaseStatementAsync(context, leaseKey, leaseDuration, timeoutObserved, token));
    }

    private static async Task<JobLeaseRenewalResult> RenewLeaseStatementAsync(
        JobSchedulerDbContext context, JobLeaseKey key, TimeSpan duration, bool timeoutObserved, CancellationToken token)
    {
        // A waiting worker may have lost its lease by the time the lock is granted. Sample the volatile clock
        // exactly once after FOR UPDATE, and use that same instant for the fence, grant and timeout evidence.
        var table = TableSql<JobExecutionEntity>(context);
        var sql = $$"""
            WITH held AS (
                SELECT "InstanceId", "LeaseExpiresAtUtcTicks" FROM {{table}}
                WHERE "SchedulerScopeKey" = {0} AND "InstanceId" = {1}
                    AND "State" = 'Running' AND "RunningWorkerInstanceId" = {2}
                    AND "ExecutionLeaseToken" = {3} FOR UPDATE
            ), grant_time AS (
                SELECT "InstanceId", "LeaseExpiresAtUtcTicks",
                    {{DATABASE_CLOCK_TICKS_SQL}} AS "Observed"
                FROM held
            )
            UPDATE {{table}} AS e SET
                "LeaseExpiresAtUtcTicks" = g."Observed" + {4},
                "TimeoutObservedAtUtcTicks" = CASE WHEN {5}
                    THEN COALESCE(e."TimeoutObservedAtUtcTicks", g."Observed") ELSE e."TimeoutObservedAtUtcTicks" END,
                "ConcurrencyToken" = {6}
            FROM grant_time g
            WHERE e."SchedulerScopeKey" = {0} AND e."InstanceId" = g."InstanceId"
                AND g."LeaseExpiresAtUtcTicks" > g."Observed"
            RETURNING e."LeaseExpiresAtUtcTicks" AS "Expiry", (e."CancellationRequestedAtUtcTicks" IS NOT NULL) AS "Cancelled"
            """;
        var rows = await context.Database.SqlQueryRaw<RenewalRow>(sql, key.SchedulerScopeKey, key.InstanceId,
            key.WorkerInstanceId, key.LeaseToken, duration.Ticks, timeoutObserved, NewVersion()).ToListAsync(token);
        if (rows.Count == 0) return new JobLeaseRenewalResult { Status = JobLeaseRenewalStatus.Lost };

        var row = rows.Single();
        return new JobLeaseRenewalResult
        {
            Status = row.Cancelled ? JobLeaseRenewalStatus.CancellationRequested : JobLeaseRenewalStatus.Active,
            GrantedAtUtc = FromTicks(row.Expiry - duration.Ticks),
            LeaseExpiresAtUtc = FromTicks(row.Expiry)
        };
    }

    private sealed class RenewalRow
    {
        public long Expiry { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <inheritdoc />
    public Task<JobAttemptCompletionResult> CompleteAttemptAsync(
        JobAttemptCompletion completion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completion);
        completion.Validate();
        return WriteExecutionAsync(completion.LeaseKey.SchedulerScopeKey, completion.LeaseKey.InstanceId,
            async (dbContext, execution, token) =>
                CompleteAttempt(execution, completion, await GetUtcNowAsync(dbContext, token)),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<JobAttemptCompletionResult> ReleaseLeaseAsync(
        JobLeaseKey leaseKey,
        CancellationToken cancellationToken = default) =>
        CompleteAttemptAsync(JobAttemptCompletion.Release(leaseKey), cancellationToken);

    /// <inheritdoc />
    public Task<JobCancellationResult> RequestCancellationAsync(
        string schedulerScopeKey,
        string instanceId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ValidateIdentity(instanceId, nameof(instanceId));
        return WriteExecutionAsync(schedulerScopeKey, instanceId, async (dbContext, execution, token) =>
        {
            if (execution is null)
            {
                return new JobCancellationResult { Status = JobCancellationStatus.NotFound };
            }
            if (IsTerminal(execution.State))
            {
                return new JobCancellationResult
                {
                    Status = JobCancellationStatus.AlreadyTerminal,
                    Execution = ToExecution(execution)
                };
            }

            var now = await GetUtcNowAsync(dbContext, token);
            var decision = JobExecutionTransition.RequestCancellation(
                execution.State, FromTicks(execution.LeaseExpiresAtUtcTicks),
                execution.CancellationRequestedAtUtcTicks.HasValue, now, reason);
            if (decision.Message is { } message)
            {
                execution.CancellationRequestedAtUtcTicks = ToTicks(now);
                if (decision.Status == JobCancellationStatus.Cancelled)
                {
                    ApplyTransition(execution, new(JobExecutionState.Cancelled, message), now);
                }
                else
                {
                    execution.ConcurrencyToken = NewVersion();
                    AddHistory(execution, now, JobExecutionHistoryKind.Cancellation, message,
                        execution.RunningWorkerInstanceId);
                }
            }

            return new JobCancellationResult
            {
                Status = decision.Status,
                Execution = ToExecution(execution)
            };
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<JobLeaseMutationStatus> AppendExecutionLogAsync(
        JobExecutionLogEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entry.LeaseKey);
        entry.LeaseKey.Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Message);
        return WriteAsync(async (dbContext, token) =>
        {
            var lockedExecution = await LockExecutionAsync(dbContext, entry.LeaseKey.SchedulerScopeKey, entry.LeaseKey.InstanceId, token);
            var now = await GetUtcNowAsync(dbContext, token);
            var execution = MatchCurrentExecutionLease(lockedExecution, entry.LeaseKey, now);
            if (execution is null)
            {
                return JobLeaseMutationStatus.Lost;
            }

            execution.ConcurrencyToken = NewVersion();
            AddHistory(execution, now, JobExecutionHistoryKind.ExecutionLog, entry.Message,
                entry.LeaseKey.WorkerInstanceId, logLevel: entry.LogLevel);
            return JobLeaseMutationStatus.Applied;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JobExecutionInstance>> RecoverExpiredLeasesAsync(
        ExpiredLeaseRecoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        using var deadline = StartDeadline(cancellationToken, _operationTimeout);
        if (!await ReadAsync((context, token) => HasExpiredLeasesAsync(context, request.SchedulerScopeKey, token),
                cancellationToken, requestDeadline: deadline.Token))
            return [];

        return await WriteAsync<IReadOnlyList<JobExecutionInstance>>(async (context, token) =>
        {
            var expired = await LockExpiredLeasesAsync(context, request, token);
            if (expired.Count == 0) return [];

            var now = await GetUtcNowAsync(context, token);
            var nowTicks = ToTicks(now);
            var recovered = new List<JobExecutionInstance>(expired.Count);
            foreach (var execution in expired)
            {
                if (execution.LeaseExpiresAtUtcTicks is not { } expiry || expiry > nowTicks) continue;
                var template = Deserialize<JobExecutionTemplate>(execution.TemplateJson);
                var transition = request.ResolveOutcome(
                    now, execution.TimeoutObservedAtUtcTicks.HasValue, template, execution.LeaseLossCount,
                    execution.RetryAttempt, execution.CancellationRequestedAtUtcTicks.HasValue);
                ApplyTransition(execution, transition, now);
                recovered.Add(ToExecution(execution, template));
            }
            return recovered;
        }, cancellationToken, requestDeadline: deadline.Token);
    }

    private readonly record struct AdmissionState(DateTimeOffset Now, JobExecutionEntity? Existing, int Outstanding);

    private async Task<AdmissionState> ReadAdmissionAsync(
        JobSchedulerDbContext db, JobEnqueueRequest request, CancellationToken token, int? scheduledCapacity = null)
    {
        var executions = db.Executions.AsNoTracking().Where(row => row.SchedulerScopeKey == request.SchedulerScopeKey);
        var active = scheduledCapacity is { } limit
            ? executions.Where(row => row.OwnerKey == request.OwnerKey && row.JobKey == request.JobKey
                  && (row.State == JobExecutionState.Queued || row.State == JobExecutionState.Running))
                .Select(row => row.InstanceId).Take(limit)
            : null;
        if (UsesNativeRowLocks(db))
        {
            // A fresh statement after taking the job lock observes concurrent admissions. The clock always
            // contributes one row, including when this ID is new. Only scheduled occurrences need capacity.
            var clock = DatabaseClockTicks(db);
            var state = active is null
                ? clock.Select(ticks => new { Ticks = ticks, Count = 0 })
                : clock.Select(ticks => new { Ticks = ticks, Count = active.Count() });
            return await state.LeftJoin(executions, _ => request.InstanceId, row => row.InstanceId,
                    (value, row) => new AdmissionState(FromTicks(value.Ticks), row, value.Count))
                .SingleAsync(token);
        }

        return new AdmissionState(await GetUtcNowAsync(db, token),
            await executions.SingleOrDefaultAsync(row => row.InstanceId == request.InstanceId, token),
            active is null ? 0 : await active.CountAsync(token));
    }

    private async Task<JobExecutionInstance> EnqueueAsync(
        JobSchedulerDbContext db, JobExecutionAdmission admission, JobDefinitionEntity? definition, CancellationToken token)
        => Enqueue(db, admission, definition, await ReadAdmissionAsync(db, admission.Request, token));

    private JobExecutionInstance Enqueue(JobSchedulerDbContext dbContext, JobExecutionAdmission admission,
        JobDefinitionEntity? definition, AdmissionState state)
    {
        var request = admission.Request;
        if (state.Existing is { } existing)
        {
            var initialAvailability = admission.Origin == JobExecutionOrigin.Triggered && request.AvailableAtUtc.HasValue
                ? ReadInitialAvailability(existing.TemplateJson)
                : null;
            return admission.ResolveReplay(ToExecution(existing), initialAvailability);
        }

        if (definition is not { IsPresent: true })
            throw new JobDefinitionNotFoundException(
                $"Job '{request.OwnerKey}/{request.JobKey}' is absent from the latest owner snapshot in scope '{request.SchedulerScopeKey}'.");

        var template = admission.ScheduledTemplate ?? admission.CaptureTemplate(ToDefinition(definition));
        var now = state.Now;
        var availableAtUtc = request.AvailableAtUtc?.ToUniversalTime() ?? now;
        var entity = new JobExecutionEntity
        {
            SchedulerScopeKey = template.SchedulerScopeKey,
            InstanceId = request.InstanceId,
            TemplateJson = admission.Origin == JobExecutionOrigin.Triggered
                ? SerializeTriggeredTemplate(template, availableAtUtc)
                : Serialize(template),
            OwnerKey = template.OwnerKey,
            JobKey = template.JobKey,
            JobArgs = request.JobArgs,
            Origin = admission.Origin,
            RecurringOccurrenceUtcTicks = ToTicks(admission.RecurringOccurrenceUtc),
            AvailableAtUtcTicks = ToTicks(availableAtUtc),
            State = JobExecutionState.Queued,
            CreatedAtUtcTicks = ToTicks(now),
            ConcurrencyToken = NewVersion()
        };
        AddHistory(entity, now, JobExecutionHistoryKind.StateTransition, request.EnqueueReason,
            newState: entity.State, logLevel: LogLevel.Information);
        dbContext.Executions.Add(entity);
        return ToExecution(entity, template);
    }

    // The execution snapshot is immutable. Keep this admission fact out of the public declaration
    // template and cursor equality, and never derive it from the mutable queue time or prunable history.
    private static string SerializeTriggeredTemplate(JobExecutionTemplate template, DateTimeOffset initialAvailableAtUtc)
    {
        var snapshot = JsonSerializer.SerializeToNode(template, JSON_OPTIONS)!.AsObject();
        snapshot[INITIAL_AVAILABILITY_PROPERTY] = initialAvailableAtUtc;
        return snapshot.ToJsonString(JSON_OPTIONS);
    }

    private static DateTimeOffset? ReadInitialAvailability(string templateJson)
    {
        using var snapshot = JsonDocument.Parse(templateJson);
        return snapshot.RootElement.TryGetProperty(INITIAL_AVAILABILITY_PROPERTY, out var value)
            ? value.GetDateTimeOffset()
            : null;
    }

    private JobAttemptCompletionResult CompleteAttempt(
        JobExecutionEntity? lockedExecution,
        JobAttemptCompletion completion,
        DateTimeOffset now)
    {
        var execution = MatchCurrentExecutionLease(lockedExecution, completion.LeaseKey, now);
        if (execution is null)
        {
            return new JobAttemptCompletionResult { Status = JobAttemptCompletionStatus.Lost };
        }

        var template = Deserialize<JobExecutionTemplate>(execution.TemplateJson);
        var transition = completion.ResolveOutcome(
            now, execution.RetryAttempt, template.RetryCount, execution.CancellationRequestedAtUtcTicks.HasValue);
        ApplyTransition(execution, transition, now);
        return new JobAttemptCompletionResult
        {
            Status = JobAttemptCompletionStatus.Applied,
            Execution = ToExecution(execution, template)
        };
    }

    private void ApplyTransition(
        JobExecutionEntity execution,
        JobExecutionTransition transition,
        DateTimeOffset now)
    {
        var previous = execution.State;
        execution.State = transition.NewState;
        if (transition.CountsLeaseLoss) execution.LeaseLossCount++;
        if (transition.ConsumesRetryAttempt) execution.RetryAttempt++;
        if (transition.AvailableAtUtc is { } availableAtUtc)
        {
            execution.AvailableAtUtcTicks = ToTicks(availableAtUtc);
        }
        else
        {
            execution.CompletedAtUtcTicks = ToTicks(now);
        }

        AddHistory(execution, now, JobExecutionHistoryKind.StateTransition, transition.HistoryMessage,
            execution.RunningWorkerInstanceId, previous, execution.State, transition.HistoryLogLevel);
        ClearExecutionLease(execution);
        execution.ConcurrencyToken = NewVersion();
    }

    private static JobExecutionEntity? MatchCurrentExecutionLease(
        JobExecutionEntity? execution,
        JobLeaseKey key,
        DateTimeOffset now) =>
        execution is { State: JobExecutionState.Running, LeaseExpiresAtUtcTicks: { } expiresAt }
        && execution.SchedulerScopeKey == key.SchedulerScopeKey
        && execution.InstanceId == key.InstanceId
        && execution.RunningWorkerInstanceId == key.WorkerInstanceId
        && execution.ExecutionLeaseToken == key.LeaseToken
        && expiresAt > ToTicks(now)
            ? execution : null;

    private static void ClearExecutionLease(JobExecutionEntity entity)
    {
        entity.RunningWorkerInstanceId = null;
        entity.ExecutionLeaseToken = null;
        entity.LeaseExpiresAtUtcTicks = null;
        if (entity.State == JobExecutionState.Queued)
        {
            entity.CancellationRequestedAtUtcTicks = null;
        }
    }

    private void AddHistory(
        JobExecutionEntity execution,
        DateTimeOffset timestamp,
        JobExecutionHistoryKind kind,
        string message,
        string? workerInstanceId = null,
        JobExecutionState? previousState = null,
        JobExecutionState? newState = null,
        LogLevel logLevel = LogLevel.Information)
    {
        execution.History.Add(new JobExecutionHistoryEntity
        {
            SchedulerScopeKey = execution.SchedulerScopeKey,
            InstanceId = execution.InstanceId,
            Sequence = execution.NextHistorySequence++,
            TimestampUtcTicks = ToTicks(timestamp),
            Kind = kind,
            PreviousState = previousState,
            NewState = newState,
            LogLevel = logLevel,
            Message = _historyLimits.NormalizeMessage(message),
            WorkerInstanceId = workerInstanceId
        });
    }

    private static JobExecutionInstance ToExecution(JobExecutionEntity entity) =>
        ToExecution(entity, Deserialize<JobExecutionTemplate>(entity.TemplateJson));

    private static JobExecutionInstance ToExecution(JobExecutionEntity entity, JobExecutionTemplate template) => new()
    {
        InstanceId = entity.InstanceId,
        Template = template,
        JobArgs = entity.JobArgs,
        Origin = entity.Origin,
        RecurringOccurrenceUtc = FromTicks(entity.RecurringOccurrenceUtcTicks),
        SkipReason = entity.SkipReason,
        AvailableAtUtc = FromTicks(entity.AvailableAtUtcTicks),
        State = entity.State,
        CreatedAtUtc = FromTicks(entity.CreatedAtUtcTicks),
        StartedAtUtc = FromTicks(entity.StartedAtUtcTicks),
        CompletedAtUtc = FromTicks(entity.CompletedAtUtcTicks),
        ExecutionAttempt = entity.ExecutionAttempt,
        RetryAttempt = entity.RetryAttempt,
        LeaseLossCount = entity.LeaseLossCount,
        RunningWorkerInstanceId = entity.RunningWorkerInstanceId,
        LeaseExpiresAtUtc = FromTicks(entity.LeaseExpiresAtUtcTicks),
        CancellationRequestedAtUtc = FromTicks(entity.CancellationRequestedAtUtcTicks)
    };

    private static JobExecutionInstance ToExecutionDetail(JobExecutionEntity entity) =>
        ToExecution(entity) with
        {
            History = entity.History.OrderBy(item => item.Sequence).Select(item => new JobExecutionHistoryEntry
            {
                TimestampUtc = FromTicks(item.TimestampUtcTicks),
                Kind = item.Kind,
                PreviousState = item.PreviousState,
                NewState = item.NewState,
                LogLevel = item.LogLevel,
                Message = item.Message,
                WorkerInstanceId = item.WorkerInstanceId
            }).ToArray()
        };

    private static bool IsTerminal(JobExecutionState state) =>
        state is JobExecutionState.Succeeded
            or JobExecutionState.Failed
            or JobExecutionState.Cancelled
            or JobExecutionState.Skipped;

    private static void ValidatePositiveDuration(TimeSpan duration, string parameterName)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(parameterName, duration, "Duration must be greater than zero.");
        }
    }
    private static IQueryable<JobExecutionEntity> FilterExecutions(JobSchedulerDbContext dbContext, JobExecutionQuery query)
    {
        var filtered = dbContext.Executions.AsNoTracking()
            .Where(item => item.SchedulerScopeKey == query.SchedulerScopeKey);
        if (!string.IsNullOrWhiteSpace(query.OwnerKey))
        {
            filtered = filtered.Where(item => item.OwnerKey == query.OwnerKey);
        }
        if (!string.IsNullOrWhiteSpace(query.JobKey))
        {
            filtered = filtered.Where(item => item.JobKey == query.JobKey);
        }
        if (query.States is { Count: > 0 })
        {
            filtered = filtered.Where(item => query.States.Contains(item.State));
        }
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var search = query.SearchText.ToLower();
            filtered = filtered.Where(item =>
                item.InstanceId.ToLower().Contains(search) || item.JobKey.ToLower().Contains(search));
        }
        if (query.CreatedAfterUtc is { } createdAfter)
        {
            var ticks = ToTicks(createdAfter);
            filtered = filtered.Where(item => item.CreatedAtUtcTicks >= ticks);
        }
        if (query.CreatedBeforeUtc is { } createdBefore)
        {
            var ticks = ToTicks(createdBefore);
            filtered = filtered.Where(item => item.CreatedAtUtcTicks <= ticks);
        }

        if (query.CompletedAfterUtc is { } completedAfter)
        {
            var ticks = ToTicks(completedAfter);
            filtered = filtered.Where(item => item.CompletedAtUtcTicks >= ticks);
        }
        if (query.CompletedBeforeUtc is { } completedBefore)
        {
            var ticks = ToTicks(completedBefore);
            filtered = filtered.Where(item => item.CompletedAtUtcTicks <= ticks);
        }

        return filtered;
    }

}
