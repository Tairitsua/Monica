using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Monica.Core.ApplicationRoles;

/// <summary>Last actual readiness endpoint response. Missing results mean the endpoint has not been probed.</summary>
public sealed record ReadinessProbeSnapshot(DateTimeOffset CheckedAt, HealthStatus Status,
    IReadOnlyList<ReadinessProbeEntry> Entries, int StatusCode);

/// <summary>One readiness result and its optional static role attribution. No probe payload is retained.</summary>
public sealed record ReadinessProbeEntry(string Name, string? RoleId, HealthStatus Status);

/// <summary>Passive view of the mapped readiness endpoint. Reading never executes checks.</summary>
public interface IReadinessProbeSource
{
    /// <summary>Whether this host mapped the readiness endpoint.</summary>
    bool IsMapped { get; }

    /// <summary>Last recorded response, or null before the first request.</summary>
    ReadinessProbeSnapshot? Last { get; }
}
