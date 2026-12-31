using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;
using Monica.ServiceDiscovery.Models;

namespace Monica.ServiceDiscovery.UI.State;

/// <summary>Join only on full process identity. An absent or expired summary cannot remove a registration.</summary>
internal sealed class ReplicaEvidence
{
    internal ReplicaEvidence(DiscoveryEvidence directory, string app, IReadOnlyCollection<ReplicaSummary> runs,
        bool readFailed, bool canViewHealth)
    {
        var service = directory.ServiceById.GetValueOrDefault(app);
        var candidates = runs.Where(run => run.AppId == app).ToDictionary(run => run.RunId);
        var local = directory.LocalRegistration;
        var currentIds = new HashSet<Guid>();
        var baseline = service?.Instances.Select(row => row.Version).OfType<string>()
            .GroupBy(version => version).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
            .FirstOrDefault()?.Key;
        Current = (service?.Instances ?? []).Select(instance =>
        {
            var state = instance.State;
            var publication = state.Diagnostics?.Publication;
            ReplicaSummary? summary = null;
            if (publication is not null)
            {
                currentIds.Add(publication.RunId);
                if (publication.Enabled && candidates.GetValueOrDefault(publication.RunId) is { } match &&
                    match.InstanceId == state.InstanceId) summary = match;
            }
            var report = canViewHealth ? state.Diagnostics?.RoleHealth : null;
            if (canViewHealth && ReferenceEquals(local, instance) && directory.Topology.LocalRoleHealth is { } host)
                report = host.Roles.Where(role => role.IsActiveOnCurrentHost)
                    .Select(role => new RegisteredRoleHealth(role.RoleId, role.Status, role.ResourceCount, role.ObservedCount)).ToArray();

            var status = publication switch
            {
                null => "Legacy",
                { Enabled: false } => "Disabled",
                _ when readFailed => "ReadFailed",
                { Failed: true } => "PublishFailed",
                _ when summary is not null => directory.At - summary.CapturedAt.UtcDateTime > TimeSpan.FromMinutes(1) ? "Stale" : "Available",
                { PublishedAt: null } => "Pending",
                _ => "Missing"
            };
            return new ReplicaRow(state.InstanceId, publication?.RunId, instance, summary, report,
                ReferenceEquals(instance, local), status)
            {
                VersionSkew = instance.Version is not null && instance.Version != baseline
            };
        }).OrderByDescending(row => row.Attention).ThenBy(row => row.InstanceId, StringComparer.Ordinal).ToArray();

        History = candidates.Values.Where(run => !currentIds.Contains(run.RunId)).OrderByDescending(run => run.CapturedAt)
            .Select(run =>
            {
                var next = Current.FirstOrDefault(row => row.InstanceId == run.InstanceId &&
                    row.Registration?.State.Diagnostics?.Publication?.StartedAt > run.StartedAt);
                return new ReplicaRow(run.InstanceId, run.RunId, null, run, canViewHealth ? run.Roles : null,
                    false, next is null ? "Unregistered" : "Replaced", next?.RunId);
            }).ToArray();

        Roles = (service?.State.RoleIds ?? []).Concat(directory.Roles.Where(role => role.App == app).Select(role => role.Id))
            .Concat(Current.SelectMany(row => row.Reports ?? []).Select(role => role.RoleId))
            .Distinct(StringComparer.Ordinal).OrderByDescending(id => Current.Select(row => row.Report(id)?.Status).Max())
            .ThenBy(id => id, StringComparer.Ordinal).ToArray();
        Resources = Current.SelectMany(row => row.Resources).GroupBy(resource => resource.Key, StringComparer.Ordinal)
            .Select(group => new ResourceComparison(group.Key, group.ToArray()))
            .OrderByDescending(group => group.Diverges).ThenByDescending(group => group.Worst)
            .ThenByDescending(group => group.HasGap).ThenBy(group => group.Key, StringComparer.Ordinal).ToArray();
    }

    internal ReplicaRow[] Current { get; }
    internal ReplicaRow[] History { get; }
    internal string[] Roles { get; }
    internal ResourceComparison[] Resources { get; }
}

internal sealed record ReplicaRow(string InstanceId, Guid? RunId, InstanceRow? Registration, ReplicaSummary? Summary,
    IReadOnlyList<RegisteredRoleHealth>? Reports, bool Local, string Status, Guid? Successor = null)
{
    internal bool VersionSkew { get; init; }
    internal bool OldProbe => Summary?.Readiness is { } response &&
        (Registration?.At ?? Summary.CapturedAt.UtcDateTime) - response.CheckedAt.UtcDateTime > TimeSpan.FromMinutes(5);
    internal bool ProbeIssue => !OldProbe && Summary?.Readiness is { } response &&
        (response.StatusCode >= 500 || response.Status != Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
    internal IReadOnlyList<ReplicaResource> Resources => Summary?.Resources ?? [];
    internal RegisteredRoleHealth? Report(string id) => Reports?.FirstOrDefault(role => role.RoleId == id);
    internal ReplicaResource? Lead { get; } = Summary?.Resources.MaxBy(resource =>
        (resource.Health, ResourceComparison.HasDeliveryGap(resource), resource.RetainedExceptions, resource.Inbound is not null));
    internal int Observed => Resources.Count(resource => resource.Health != RuntimeResourceHealth.Unknown);
    internal bool Attention => Registration?.Health is "Offline" or "Unhealthy" ||
        Status is "Stale" or "PublishFailed" || Lead?.Health is RuntimeResourceHealth.Degraded or RuntimeResourceHealth.Unhealthy ||
        Reports?.Any(role => role.Status is RoleHealthStatus.Degraded or RoleHealthStatus.Unhealthy) == true ||
        ProbeIssue || Summary is null || VersionSkew;
    internal string? Version => Registration?.Version ?? Summary?.Version;
    internal bool Matches(string? term) => string.IsNullOrWhiteSpace(term) ||
        new[] { InstanceId, RunId?.ToString("N"), Version }.Concat(Resources.Select(item => item.Key))
            .Any(value => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
}

/// <summary>Compare observations only. A visible time gap never changes a health report or routing decision.</summary>
internal sealed class ResourceComparison(string key, ReplicaResource[] samples)
{
    internal string Key { get; } = key;
    internal RuntimeResourceHealth Worst { get; } = samples.Max(resource => resource.Health);
    internal bool HasGap { get; } = samples.Any(HasDeliveryGap);
    internal bool Diverges => HasGap || Worst is RuntimeResourceHealth.Unhealthy or RuntimeResourceHealth.Degraded ||
        samples.Any(resource => resource.Health != Worst || resource.RetainedExceptions > 0) || _spread >= GapThreshold;

    private readonly TimeSpan? _spread = Spread(samples);
    internal static readonly TimeSpan GapThreshold = TimeSpan.FromMinutes(2);

    private static TimeSpan? Spread(ReplicaResource[] resources)
    {
        var completions = resources.Select(resource => resource.Inbound?.LastCompletedAt ?? resource.LastProgressAt);
        return completions.Max() - completions.Min();
    }

    internal static bool HasDeliveryGap(ReplicaResource resource) =>
        resource.Inbound?.LastReceivedAt - resource.Inbound?.LastCompletedAt >= GapThreshold ||
        resource.Outbound?.LastCompletedAt - resource.Inbound?.LastCompletedAt >= GapThreshold ||
        resource.Outbound?.LastReceivedAt - resource.Outbound?.LastCompletedAt >= GapThreshold;
}
