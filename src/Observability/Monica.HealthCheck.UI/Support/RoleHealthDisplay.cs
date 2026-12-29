using Microsoft.Extensions.Diagnostics.HealthChecks;
using Monica.Core.ApplicationRoles;
using Monica.HealthCheck.Facades;
using Monica.UI.Icons;
using Monica.UI.Routing;
using Monica.UI.Shared.Components.Visual;

namespace Monica.HealthCheck.UI.Support;

internal static class RoleHealthDisplay
{
    internal static readonly RoleHealthStatus[] LocalStates =
    [
        RoleHealthStatus.Unhealthy, RoleHealthStatus.Degraded, RoleHealthStatus.Initializing,
        RoleHealthStatus.Healthy, RoleHealthStatus.Unobserved
    ];

    public static string Icon(RoleHealthStatus status) => status switch
    {
        RoleHealthStatus.Unhealthy => MoIcons.Error,
        RoleHealthStatus.Degraded => MoIcons.Warning,
        RoleHealthStatus.Healthy => MoIcons.Success,
        RoleHealthStatus.Initializing => MoIcons.Clock,
        _ => MoIcons.Circle
    };

    public static string Icon(HealthStatus status) => status switch
    {
        HealthStatus.Unhealthy => MoIcons.Error,
        HealthStatus.Degraded => MoIcons.Warning,
        _ => MoIcons.Success
    };

    public static MoVisualRole Color(HealthStatus status, bool expired) =>
        expired ? MoVisualRole.Neutral : status switch
        {
            HealthStatus.Unhealthy => MoVisualRole.Error,
            HealthStatus.Degraded => MoVisualRole.Warning,
            _ => MoVisualRole.Success
        };

    public static bool Expired(RoleHealthDashboardSnapshot snapshot) =>
        snapshot.LastReadinessProbe is { } probe && snapshot.CheckedAt - probe.CheckedAt > TimeSpan.FromMinutes(5);

    public static bool NeedsAttention(RoleHealthEntrySnapshot role) =>
        role.Status is RoleHealthStatus.Unhealthy or RoleHealthStatus.Degraded;

    // Only compare a reported local issue with a complete set of fresh, attributed passes.
    public static HashSet<string> ProbeDrift(RoleHealthDashboardSnapshot snapshot)
    {
        if (snapshot.LastReadinessProbe is not { } probe || Expired(snapshot)) return [];
        var passed = probe.Entries.Where(check => check.RoleId is not null)
            .GroupBy(check => check.RoleId!, StringComparer.Ordinal)
            .Where(group => group.All(check => check.Status == HealthStatus.Healthy))
            .Select(group => group.Key);
        return snapshot.Host.Roles.Where(NeedsAttention).Select(role => role.RoleId)
            .Intersect(passed, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
    }

    public static string? InstanceLink(RoleHealthEntrySnapshot role, bool authorized) =>
        authorized && role.IsActiveOnCurrentHost && role.ResourceCount > 0
            ? $"{WorkbenchRoutes.RuntimeInstances.TrimStart('/')}?role={Uri.EscapeDataString(role.RoleId)}"
            : null;

    public static MoVisualRole Color(RoleHealthStatus status) => status switch
    {
        RoleHealthStatus.Unhealthy => MoVisualRole.Error,
        RoleHealthStatus.Degraded => MoVisualRole.Warning,
        RoleHealthStatus.Healthy => MoVisualRole.Success,
        RoleHealthStatus.Initializing => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };

    public static int Severity(RoleHealthEntrySnapshot role) =>
        role.IsActiveOnCurrentHost ? Array.IndexOf(LocalStates, role.Status) : LocalStates.Length;
}
