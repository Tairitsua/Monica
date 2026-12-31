using System.Globalization;
using Monica.JobScheduler.Models.Execution;
using Monica.UI.Routing;

namespace Monica.JobScheduler.UI.Support;

internal sealed record ExecutionView(string? Owner = null, string? Job = null, JobExecutionState[]? States = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, string? InstanceId = null, string? Search = null);

/// <summary>Preserves opaque identities and exact half-open intervals when moving from evidence to the ledger.</summary>
internal static class SchedulerRouteBuilder
{
    internal static string Ledger(JobExecutionQuery query, DateTimeOffset? from = null, DateTimeOffset? to = null, string? instanceId = null) =>
        Ledger(new ExecutionView(query.OwnerKey, query.JobKey, query.States?.ToArray(), from, to, instanceId, query.SearchText),
            query.CompletedAfterUtc is not null || query.CompletedBeforeUtc is not null);

    internal static string Ledger(ExecutionView view, bool completed = false)
    {
        var values = new List<string>();
        void Add(string key, string? value) { if (value is not null) values.Add($"{key}={Uri.EscapeDataString(value)}"); }
        Add("time", completed ? "completed" : null);
        Add("owner", view.Owner);
        Add("job", view.Job);
        Add("q", view.Search);
        Add("states", view.States is { Length: > 0 } states ? string.Join(',', states) : null);
        Add("from", view.From?.ToString("O", CultureInfo.InvariantCulture));
        Add("to", view.To?.ToString("O", CultureInfo.InvariantCulture));
        Add("instanceId", view.InstanceId);
        return WorkbenchRoutes.JobExecutions.TrimStart('/') + (values.Count == 0 ? "" : "?" + string.Join('&', values));
    }
}
