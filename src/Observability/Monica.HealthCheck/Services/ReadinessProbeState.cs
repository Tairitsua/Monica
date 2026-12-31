using System.Collections.Concurrent;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Monica.Core.ApplicationRoles;

namespace Monica.HealthCheck.Services;

internal sealed class ReadinessProbeState : IReadinessProbeSource
{
    private readonly ConcurrentDictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);
    private volatile ReadinessProbeSnapshot? _last;

    internal void Register(string check, string role) => _owners[check] = role;

    // Only the readiness response writer publishes results. Never retain descriptions, data or exceptions.
    internal void Record(HealthReport report, int statusCode)
    {
        var entries = report.Entries.Select(pair => new ReadinessProbeEntry(
            pair.Key, _owners.GetValueOrDefault(pair.Key), pair.Value.Status)).ToArray();
        _last = new ReadinessProbeSnapshot(DateTimeOffset.UtcNow, report.Status, entries, statusCode);
    }

    public bool IsMapped { get; internal set; }
    public ReadinessProbeSnapshot? Last => _last;
}
