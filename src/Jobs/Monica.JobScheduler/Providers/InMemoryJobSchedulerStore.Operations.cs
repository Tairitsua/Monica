using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;

namespace Monica.JobScheduler.Providers;

public sealed partial class InMemoryJobSchedulerStore
{
    /// <inheritdoc />
    public async Task<JobOperationalSummary?> GetOperationalSummaryAsync(
        string schedulerScopeKey,
        JobId jobId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        jobId.Validate();
        var page = await QueryOperationalSummariesAsync(
            schedulerScopeKey,
            new JobDefinitionQuery { OwnerKey = jobId.OwnerKey, JobKey = jobId.JobKey },
            cancellationToken);
        return page.Items.SingleOrDefault();
    }

    /// <inheritdoc />
    public Task<QueryResult<JobOperationalSummary>> QueryOperationalSummariesAsync(
        string schedulerScopeKey,
        JobDefinitionQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentNullException.ThrowIfNull(query);
        if (query.PageNumber < 1 || query.PageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Page number and size must be positive.");
        }
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var filtered = FilterDefinitions(GetScopeDefinitions(schedulerScopeKey), query);
            var ordered = filtered.ApplyDefinitionOrdering(query).ToArray();
            var definitions = ordered
                .Skip((query.PageNumber - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToArray();
            if (definitions.Length == 0)
            {
                return Task.FromResult(new QueryResult<JobOperationalSummary>([], ordered.Length));
            }

            var definitionKeys = definitions
                .Select(DefinitionKeyOf)
                .ToHashSet();
            var executions = _executionInstances.Values
                .Where(execution => definitionKeys.Contains(DefinitionKeyOf(execution.Template)))
                .ToArray();
            var latestExecutions = executions
                .GroupBy(static execution => new JobId(execution.Template.OwnerKey, execution.Template.JobKey))
                .ToDictionary(
                    static group => group.Key,
                    static group => ToSummary(group
                        .OrderByDescending(static execution => execution.CreatedAtUtc)
                        .ThenByDescending(static execution => execution.InstanceId, StringComparer.Ordinal)
                        .First()));
            var activeCounts = executions
                .Where(static execution => execution.State is JobExecutionState.Queued or JobExecutionState.Running)
                .GroupBy(static execution => (execution.Template.OwnerKey, execution.Template.JobKey, execution.State))
                .ToDictionary(static group => group.Key, static group => group.Count());

            var summaries = definitions.Select(definition =>
            {
                var jobId = definition.Id;
                _recurringCursors.TryGetValue(DefinitionKeyOf(definition), out var cursor);
                return JobOperationalSummary.Create(definition, cursor is not null,
                    cursor?.SuspensionReasons ?? JobRecurringScheduleSuspensionReason.None, cursor?.NextOccurrenceUtc,
                    latestExecutions.GetValueOrDefault(jobId),
                    activeCounts.GetValueOrDefault((jobId.OwnerKey, jobId.JobKey, JobExecutionState.Queued)),
                    activeCounts.GetValueOrDefault((jobId.OwnerKey, jobId.JobKey, JobExecutionState.Running)));
            }).ToList();

            return Task.FromResult(new QueryResult<JobOperationalSummary>(summaries, ordered.Length));
        }
    }
}
