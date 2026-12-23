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
    private const int CLEANUP_DEFINITION_PAGE_SIZE = 256;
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
            var entity = await LoadExecutionAsync(
                dbContext, schedulerScopeKey, instanceId, includeHistory: true, token);
            return entity is null ? null : ToExecutionDetail(entity);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<QueryResult<JobExecutionInstance>> QueryExecutionsAsync(
        JobExecutionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        return ReadAsync(async (dbContext, token) =>
        {
            var filtered = FilterExecutions(dbContext, query);

            var totalCount = await filtered.CountAsync(token);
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
            var entities = await ordered
                .Skip((query.PageNumber - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToListAsync(token);
            return new QueryResult<JobExecutionInstance>(entities.Select(ToExecution).ToList(), totalCount);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<JobExecutionState, int>> GetExecutionStateStatisticsAsync(
        string schedulerScopeKey,
        DateTimeOffset? startTimeUtc = null,
        DateTimeOffset? endTimeUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        return ReadAsync(async (dbContext, token) =>
        {
            var query = dbContext.Executions.AsNoTracking()
                .Where(item => item.SchedulerScopeKey == schedulerScopeKey);
            if (startTimeUtc is { } start)
            {
                var ticks = ToTicks(start);
                query = query.Where(item => item.CreatedAtUtcTicks >= ticks);
            }
            if (endTimeUtc is { } end)
            {
                var ticks = ToTicks(end);
                query = query.Where(item => item.CreatedAtUtcTicks <= ticks);
            }

            var grouped = await query.GroupBy(item => item.State)
                .Select(group => new { State = group.Key, Count = group.Count() })
                .ToDictionaryAsync(item => item.State, item => item.Count, token);
            return (IReadOnlyDictionary<JobExecutionState, int>)Enum.GetValues<JobExecutionState>()
                .ToDictionary(state => state, state => grouped.GetValueOrDefault(state));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<JobId, JobExecutionInstance?>> GetLatestExecutionsAsync(
        string schedulerScopeKey,
        string ownerKey,
        IEnumerable<JobId> jobIds,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ValidateIdentity(ownerKey, nameof(ownerKey));
        ArgumentNullException.ThrowIfNull(jobIds);
        var ids = jobIds.Distinct().ToArray();
        foreach (var jobId in ids)
        {
            jobId.Validate();
            if (!string.Equals(jobId.OwnerKey, ownerKey, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Requested job '{jobId}' belongs to owner '{jobId.OwnerKey}', not '{ownerKey}'.",
                    nameof(jobIds));
            }
        }
        return ReadAsync(async (dbContext, token) =>
        {
            var latest = new Dictionary<JobId, JobExecutionInstance?>(ids.Length);
            foreach (var jobId in ids)
            {
                var entity = await dbContext.Executions.AsNoTracking()
                    .Where(item => item.SchedulerScopeKey == schedulerScopeKey
                                   && item.OwnerKey == ownerKey
                                   && item.JobKey == jobId.JobKey)
                    .OrderByDescending(item => item.CreatedAtUtcTicks)
                    .ThenByDescending(item => item.InstanceId)
                    .FirstOrDefaultAsync(token);
                latest.Add(jobId, entity is null ? null : ToExecution(entity));
            }

            return (IReadOnlyDictionary<JobId, JobExecutionInstance?>)latest;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetExecutionCleanupCandidatesAsync(
        string schedulerScopeKey,
        IReadOnlyDictionary<JobId, JobHistoryRetentionPolicy> retentionPolicies,
        int maxRetainedOrphanedExecutions,
        int maxDeletions,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentNullException.ThrowIfNull(retentionPolicies);
        if (maxRetainedOrphanedExecutions < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRetainedOrphanedExecutions),
                maxRetainedOrphanedExecutions,
                "Orphan retention cannot be negative.");
        }
        if (maxDeletions < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDeletions),
                maxDeletions,
                "The cleanup result bound must be greater than zero.");
        }

        return ReadAsync(async (dbContext, token) =>
        {
            var now = await GetUtcNowAsync(dbContext, token);
            var candidates = new Dictionary<string, long>(StringComparer.Ordinal);
            var definitionOffset = 0;
            while (true)
            {
                // Definitions are paged independently from execution rows. Each per-definition query below is also
                // capped by the global result bound, so no cleanup pass materializes an unbounded terminal history.
                var definitions = await TerminalExecutions(dbContext, schedulerScopeKey)
                    .Select(item => new { item.OwnerKey, item.JobKey })
                    .Distinct()
                    .OrderBy(item => item.OwnerKey)
                    .ThenBy(item => item.JobKey)
                    .Skip(definitionOffset)
                    .Take(CLEANUP_DEFINITION_PAGE_SIZE)
                    .ToArrayAsync(token);
                foreach (var definition in definitions)
                {
                    var terminal = TerminalExecutions(dbContext, schedulerScopeKey)
                        .Where(item => item.OwnerKey == definition.OwnerKey && item.JobKey == definition.JobKey);
                    var jobId = new JobId(definition.OwnerKey, definition.JobKey);
                    var hasPolicy = retentionPolicies.TryGetValue(jobId, out var policy);
                    var maxRecords = hasPolicy ? policy!.MaxRecords : maxRetainedOrphanedExecutions;
                    if (maxRecords > 0)
                    {
                        var terminalCount = await terminal.CountAsync(token);
                        var countCandidateCount = Math.Min(maxDeletions, terminalCount - maxRecords);
                        if (countCandidateCount > 0)
                        {
                            var countCandidates = await OldestCleanupCandidates(terminal)
                                .Take(countCandidateCount)
                                .ToArrayAsync(token);
                            MergeCleanupCandidates(candidates, countCandidates, maxDeletions);
                        }
                    }

                    if (hasPolicy && policy!.MaxDays is > 0)
                    {
                        var cutoffTicks = ToTicks(now.AddDays(-policy.MaxDays.Value));
                        var ageCandidates = await OldestCleanupCandidates(terminal.Where(item =>
                                (item.CompletedAtUtcTicks ?? item.CreatedAtUtcTicks) < cutoffTicks))
                            .Take(maxDeletions)
                            .ToArrayAsync(token);
                        MergeCleanupCandidates(candidates, ageCandidates, maxDeletions);
                    }
                }

                if (definitions.Length < CLEANUP_DEFINITION_PAGE_SIZE)
                {
                    break;
                }

                definitionOffset += definitions.Length;
            }

            return (IReadOnlyList<string>)candidates
                .OrderBy(static pair => pair.Value)
                .ThenBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select(static pair => pair.Key)
                .ToArray();
        }, cancellationToken);
    }

    private static IQueryable<JobExecutionEntity> TerminalExecutions(
        JobSchedulerDbContext dbContext,
        string schedulerScopeKey) =>
        dbContext.Executions.AsNoTracking()
            .Where(item => item.SchedulerScopeKey == schedulerScopeKey
                           && (item.State == JobExecutionState.Succeeded
                               || item.State == JobExecutionState.Failed
                               || item.State == JobExecutionState.Cancelled
                               || item.State == JobExecutionState.Skipped));

    private static IQueryable<ExecutionCleanupCandidate> OldestCleanupCandidates(
        IQueryable<JobExecutionEntity> terminal) =>
        terminal
            .OrderBy(item => item.CompletedAtUtcTicks ?? item.CreatedAtUtcTicks)
            .ThenBy(item => item.InstanceId)
            .Select(item => new ExecutionCleanupCandidate
            {
                InstanceId = item.InstanceId,
                SortTicks = item.CompletedAtUtcTicks ?? item.CreatedAtUtcTicks
            });

    private static void MergeCleanupCandidates(
        Dictionary<string, long> selected,
        IEnumerable<ExecutionCleanupCandidate> additions,
        int maxDeletions)
    {
        foreach (var addition in additions)
        {
            selected[addition.InstanceId] = addition.SortTicks;
        }
        if (selected.Count <= maxDeletions)
        {
            return;
        }

        var retained = selected
            .OrderBy(static pair => pair.Value)
            .ThenBy(static pair => pair.Key, StringComparer.Ordinal)
            .Take(maxDeletions)
            .ToArray();
        selected.Clear();
        foreach (var pair in retained)
        {
            selected.Add(pair.Key, pair.Value);
        }
    }

    /// <inheritdoc />
    public Task<int> DeleteExecutionsAsync(
        string schedulerScopeKey,
        IEnumerable<string> instanceIds,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentNullException.ThrowIfNull(instanceIds);
        var ids = instanceIds.Distinct(StringComparer.Ordinal).ToArray();
        return WriteAsync(async (dbContext, token) =>
        {
            var executions = await dbContext.Executions
                .Where(item => item.SchedulerScopeKey == schedulerScopeKey
                               && ids.Contains(item.InstanceId)
                               && (item.State == JobExecutionState.Succeeded
                                   || item.State == JobExecutionState.Failed
                                   || item.State == JobExecutionState.Cancelled
                                   || item.State == JobExecutionState.Skipped))
                .ToListAsync(token);
            dbContext.Executions.RemoveRange(executions);
            return executions.Count;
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
                    (CAST(EXTRACT(EPOCH FROM clock_timestamp()) * 10000000 AS bigint) + 621355968000000000) AS "Observed"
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

    private async Task<JobExecutionInstance> EnqueueAsync(
        JobSchedulerDbContext dbContext,
        JobExecutionAdmission admission,
        JobDefinitionEntity? definition,
        CancellationToken cancellationToken,
        DateTimeOffset? materializedAtUtc = null)
    {
        var request = admission.Request;
        var existing = await LoadExecutionAsync(
            dbContext, request.SchedulerScopeKey, request.InstanceId, includeHistory: false, cancellationToken);
        if (existing is not null)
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
        var now = materializedAtUtc ?? await GetUtcNowAsync(dbContext, cancellationToken);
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

    private static async Task<int> CountOutstandingExecutionsAsync(
        JobSchedulerDbContext dbContext,
        JobExecutionTemplate template,
        int capacity,
        CancellationToken cancellationToken)
    {
        return await dbContext.Executions.AsNoTracking()
            .Where(item => item.SchedulerScopeKey == template.SchedulerScopeKey && item.OwnerKey == template.OwnerKey
                           && item.JobKey == template.JobKey
                           && (item.State == JobExecutionState.Queued || item.State == JobExecutionState.Running))
            .Select(item => item.InstanceId).Take(capacity).CountAsync(cancellationToken);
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

    private static Task<JobExecutionEntity?> LoadExecutionAsync(
        JobSchedulerDbContext dbContext,
        string schedulerScopeKey,
        string instanceId,
        bool includeHistory,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Executions.AsNoTracking();
        if (includeHistory)
        {
            query = query.Include(item => item.History);
        }
        return query.SingleOrDefaultAsync(item =>
            item.SchedulerScopeKey == schedulerScopeKey && item.InstanceId == instanceId, cancellationToken);
    }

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

    private sealed class ExecutionCleanupCandidate
    {
        public required string InstanceId { get; init; }
        public long SortTicks { get; init; }
    }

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
