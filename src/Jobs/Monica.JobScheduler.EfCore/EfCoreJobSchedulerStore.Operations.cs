using Microsoft.EntityFrameworkCore;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;

namespace Monica.JobScheduler.EfCore;

public sealed partial class EfCoreJobSchedulerStore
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
        return ReadAsync(async (db, token) =>
        {
            // Resolve one scalar identity per job using the creation index. A timestamp alone does not break ties.
            var rows = OrderedDefinitions(db, schedulerScopeKey, query).Select(row => new
            {
                Definition = row,
                LatestId = db.Executions.Where(e => e.SchedulerScopeKey == row.Job.SchedulerScopeKey
                        && e.OwnerKey == row.Job.OwnerKey && e.JobKey == row.Job.JobKey)
                    .OrderByDescending(e => e.CreatedAtUtcTicks).ThenByDescending(e => e.InstanceId)
                    .Select(e => e.InstanceId).FirstOrDefault(),
                Queued = db.Executions.Count(e => e.SchedulerScopeKey == row.Job.SchedulerScopeKey
                    && e.OwnerKey == row.Job.OwnerKey && e.JobKey == row.Job.JobKey && e.State == JobExecutionState.Queued),
                Running = db.Executions.Count(e => e.SchedulerScopeKey == row.Job.SchedulerScopeKey
                    && e.OwnerKey == row.Job.OwnerKey && e.JobKey == row.Job.JobKey && e.State == JobExecutionState.Running)
            });
            var page = await ReadPageAsync(rows, query.PageNumber, query.PageSize, token);
            var ids = page.Items.Select(row => row.LatestId).OfType<string>().ToArray();
            var latest = ids.Length == 0 ? [] : await db.Executions.AsNoTracking()
                .Where(e => e.SchedulerScopeKey == schedulerScopeKey && ids.Contains(e.InstanceId))
                .Select(ExecutionSummary).ToDictionaryAsync(e => new JobId(e.Template.OwnerKey, e.Template.JobKey), token);

            var summaries = page.Items.ConvertAll(row =>
            {
                var definition = row.Definition.ToModel();
                var job = row.Definition.Job;
                return JobOperationalSummary.Create(definition, job.ScheduleJson.Length != 0, job.SuspensionReasons,
                    FromTicks(job.NextOccurrenceUtcTicks), latest.GetValueOrDefault(definition.Id), row.Queued, row.Running);
            });
            return new QueryResult<JobOperationalSummary>(summaries, page.TotalCount);
        }, cancellationToken);
    }
}
