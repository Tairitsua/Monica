using System.Globalization;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Preserves the accepted clock, exact identities and denominators across analytics drilldowns.</summary>
internal static class SchedulerAnalyticsPresentation
{
    internal static string Share(long part, long total)
    {
        if (total == 0) return "—";
        var ratio = (decimal)part / total;
        if (ratio is > 0 and < .001m) return "<" + .001m.ToString("P1", CultureInfo.CurrentCulture);
        if (ratio is > .999m and < 1) return ">" + .999m.ToString("P1", CultureInfo.CurrentCulture);
        return ratio.ToString("P1", CultureInfo.CurrentCulture);
    }

    internal static string Ledger(this JobExecutionAnalyticsSnapshot snapshot,
        JobExecutionState? state = null, JobExecutionAnalyticsBucket? bucket = null,
        JobExecutionAnalyticsJobRank? job = null, bool decided = false, bool created = false)
    {
        var start = bucket?.StartTimeUtc ?? snapshot.StartTimeUtc;
        var end = bucket?.EndTimeUtc ?? snapshot.EndTimeUtc;
        return SchedulerRouteBuilder.Ledger(new JobExecutionQuery
        {
            SchedulerScopeKey = string.Empty,
            OwnerKey = job?.OwnerKey ?? snapshot.OwnerKey,
            JobKey = job?.JobKey ?? snapshot.JobKey,
            States = decided ? [JobExecutionState.Succeeded, JobExecutionState.Failed] : state is { } value ? [value] : null,
            CompletedAfterUtc = created ? null : start
        }, start, end);
    }
}
