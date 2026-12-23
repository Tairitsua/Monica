using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Shared;
using Monica.JobScheduler.UI.Support;

namespace Monica.JobScheduler.UI.Components;

internal static class DefinitionCleanupLinks
{
    internal static string History(JobId id) => Ledger(id, JobSchedulerUiPresentation.GetOutcomes(hasSkipped: true));

    internal static string Ledger(JobId id, IReadOnlyCollection<JobExecutionState>? states = null) =>
        SchedulerRouteBuilder.Ledger(new JobExecutionQuery
        {
            SchedulerScopeKey = string.Empty, OwnerKey = id.OwnerKey, JobKey = id.JobKey, States = states
        }) + "&range=all";
}
