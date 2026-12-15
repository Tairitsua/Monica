using Monica.Core.Results;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.UI.UIJobScheduler.Support;

/// <summary>Loads a bounded diagnostic timeline with one count and one ordered store read.</summary>
/// <remarks>The facade checks View on every read. At most 2,000 records are loaded; truncation is visible.</remarks>
internal sealed record SchedulerExecutionSample(IReadOnlyList<JobExecutionSummary> Records, int TotalCount)
{
    internal bool IsTruncated => Records.Count < TotalCount;

    internal static async Task<Result<SchedulerExecutionSample>> LoadAsync(JobSchedulerFacade facade,
        JobExecutionQuery query, CancellationToken token)
    {
        var result = await facade.GetExecutionSampleAsync(query, token);
        token.ThrowIfCancellationRequested();
        if (result.IsFailure()) return Result.FromFailure<SchedulerExecutionSample>(result);
        var sample = result.Data!;
        return Result.Success(new SchedulerExecutionSample(sample.Items, sample.TotalCount));
    }
}
