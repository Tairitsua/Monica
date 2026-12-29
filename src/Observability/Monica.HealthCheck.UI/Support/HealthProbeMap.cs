using Monica.HealthCheck.Models;
using Monica.HealthCheck.UI.State;
using Monica.Modules;

namespace Monica.HealthCheck.UI.Support;

/// <summary>Projects tag membership and outcomes from one sanitized all-registrations read.</summary>
internal sealed class HealthProbeMap
{
    public HealthProbeMap(HealthCheckSnapshot snapshot, ModuleHealthCheckOption options)
    {
        var ordered = snapshot.Entries.OrderByDescending(entry => entry.Status)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();

        HealthProbeLane Lane(string id, string? path) =>
            new(id, path, ordered.Where(entry => HealthCheckPageSession.MatchesProbe(entry, id)).ToArray());

        var ready = Lane("ready", options.EnableReadinessEndpoint ? options.ReadinessPath : null);
        var live = Lane("live", options.EnableLivenessEndpoint ? options.LivenessPath : null);
        Lanes = [ready, live, Lane("other", null)];
        Wall = snapshot.Duration;
        Overlap = ready.Entries.Count(entry => HealthCheckPageSession.MatchesProbe(entry, "live"));
        ByDuration = ordered.OrderByDescending(entry => entry.Duration)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        Attention = ByDuration.Where(entry => entry.Status != HealthCheckState.Healthy)
            .OrderByDescending(entry => entry.Status).ToArray();
        Prominent = Attention.Length > 0 ? Attention : ByDuration.Take(5).ToArray();

        Verdict = (ready.Status, live.Status) switch
        {
            (_, HealthCheckState.Unhealthy) => ("Gates:Lost", HealthCheckState.Unhealthy),
            (HealthCheckState.Unhealthy, _) => ("Gates:Failed", HealthCheckState.Unhealthy),
            _ when ready.Path is null => ("Gates:Disabled", null),
            (null, _) => ("Gates:Missing", null),
            (HealthCheckState.Degraded, _) => ("Gates:Degraded", HealthCheckState.Degraded),
            (_, HealthCheckState.Degraded) => ("Gates:LiveSlow", HealthCheckState.Degraded),
            (_, null) => ("Gates:Ready", HealthCheckState.Healthy),
            _ => ("Gates:Healthy", HealthCheckState.Healthy)
        };
    }

    public HealthProbeLane[] Lanes { get; }
    public HealthCheckEntrySnapshot[] ByDuration { get; }
    public HealthCheckEntrySnapshot[] Attention { get; }
    public HealthCheckEntrySnapshot[] Prominent { get; }
    public TimeSpan Wall { get; }
    public int Overlap { get; }
    public int? Code => Verdict.State is { } state ? HealthProbeLane.ResponseCode(state) : null;
    public (string Key, HealthCheckState? State) Verdict { get; }
}

/// <summary>Ready and live are independent. Other, disabled and unconfigured lanes have no HTTP projection.</summary>
internal sealed record HealthProbeLane(string Id, string? Path, HealthCheckEntrySnapshot[] Entries)
{
    public HealthCheckState? Status => Path is null || Entries.Length == 0 ? null : Entries[0].Status;
    public int? Code => Status is { } state ? ResponseCode(state) : null;
    public static int ResponseCode(HealthCheckState state) => state == HealthCheckState.Unhealthy ? 503 : 200;

    public HealthCheckState Recovered(HealthCheckEntrySnapshot check) =>
        Entries.FirstOrDefault(entry => entry != check)?.Status ?? HealthCheckState.Healthy;
}
