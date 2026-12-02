using Monica.DevOps.K8S.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.DevOps.K8S.Support;

/// <summary>Classifies captured Kubernetes evidence without making a health or authorization request.</summary>
internal static class K8SInventoryPresentation
{
    internal static readonly K8SResourceType[] ResourceKinds =
        [K8SResourceType.Service, K8SResourceType.Deployment, K8SResourceType.StatefulSet, K8SResourceType.DaemonSet];
    internal static readonly K8SResourceType[] WorkloadKinds = ResourceKinds[1..];
    internal static readonly string[] Exposures = ["NodePort", "ClusterIP", "Headless", "Sidecar", "Other"];

    internal const string UNSCHEDULED_NODE = "__unscheduled__";

    internal static bool IsSidecar(K8SResourceSummary row) => row.ResourceType == K8SResourceType.Service &&
        row.Ports.Count > 0 && row.Ports.All(port => port.Name.StartsWith("dapr-", StringComparison.OrdinalIgnoreCase));

    internal static string Exposure(K8SResourceSummary row) => IsSidecar(row) ? "Sidecar" :
        string.Equals(row.ClusterIp, "None", StringComparison.OrdinalIgnoreCase) ? "Headless" :
        row.Type is "NodePort" or "ClusterIP" ? row.Type : "Other";

    internal static MoVisualRole ExposureRole(string kind) => kind switch
    {
        "NodePort" => MoVisualRole.Info,
        "ClusterIP" => MoVisualRole.Primary,
        _ => MoVisualRole.Neutral
    };

    internal static bool IsService(K8SResourceSummary row) => row.ResourceType == K8SResourceType.Service;
    internal static bool HasPodAlert(K8SResourceSummary row) => row.RestartCount > 0 || row.RelatedPods.Any(pod => pod.HasIssue);
    internal static bool IsOrphan(K8SResourceSummary row) => !IsService(row) && row.RelatedServices.Count == 0;
    internal static int? PreviousReplicas(K8SResourceSummary row) => IsService(row)
        ? null : row.RelatedWorkloads.FirstOrDefault()?.PreviousReplicas;

    internal static bool NeedsAttention(K8SResourceSummary row) => IsService(row)
        ? row.RelatedWorkloads.Any(x => x.DesiredReplicas > 0 && x.ReadyReplicas < x.DesiredReplicas)
        : row.DesiredReplicas > 0 && row.ReadyReplicas < row.DesiredReplicas;

    internal static K8SWorkloadHealth WorkloadHealth(K8SResourceSummary row) => row switch
    {
        { DesiredReplicas: 0 } => K8SWorkloadHealth.Stopped,
        { ReadyReplicas: 0 } => K8SWorkloadHealth.Unavailable,
        _ when NeedsAttention(row) => K8SWorkloadHealth.Degraded,
        _ when HasPodAlert(row) => K8SWorkloadHealth.PodAlert,
        _ => K8SWorkloadHealth.Ready
    };

    internal static MoVisualRole WorkloadRole(K8SWorkloadHealth state) => state switch
    {
        K8SWorkloadHealth.Unavailable => MoVisualRole.Error,
        K8SWorkloadHealth.Degraded => MoVisualRole.Warning,
        K8SWorkloadHealth.PodAlert => MoVisualRole.Info,
        K8SWorkloadHealth.Ready => MoVisualRole.Success,
        _ => MoVisualRole.Neutral
    };

    internal static MoVisualRole KindRole(K8SResourceType kind) => kind switch
    {
        K8SResourceType.Service => MoVisualRole.Info,
        K8SResourceType.Deployment => MoVisualRole.Primary,
        K8SResourceType.StatefulSet => MoVisualRole.Third,
        _ => MoVisualRole.Neutral
    };

    internal static MoVisualRole HealthRole(K8SResourceSummary row)
    {
        if (!IsService(row)) return WorkloadRole(WorkloadHealth(row));
        if (row.RelatedWorkloads.All(workload => workload.DesiredReplicas == 0)) return MoVisualRole.Neutral;
        if (row.RelatedWorkloads.Any(workload => workload.DesiredReplicas > 0 && workload.ReadyReplicas == 0))
            return MoVisualRole.Error;
        return NeedsAttention(row) ? MoVisualRole.Warning : MoVisualRole.Success;
    }

    internal static K8SPodHealth PodHealth(K8SPodSummary pod)
    {
        if (pod.Phase.Equals("Failed", StringComparison.OrdinalIgnoreCase) ||
            pod.Reason.Contains("backoff", StringComparison.OrdinalIgnoreCase) ||
            pod.Reason.Contains("err", StringComparison.OrdinalIgnoreCase) ||
            pod.Reason.Contains("oom", StringComparison.OrdinalIgnoreCase))
            return K8SPodHealth.Error;

        if (pod.Phase.Equals("Pending", StringComparison.OrdinalIgnoreCase) || pod.NodeName.Length == 0)
            return K8SPodHealth.Pending;

        if (!pod.IsReady) return K8SPodHealth.NotReady;
        if (pod.RestartCount > 0) return K8SPodHealth.Restarts;
        return K8SPodHealth.Healthy;
    }

    internal static MoVisualRole PodRole(K8SPodHealth health) => health switch
    {
        K8SPodHealth.Error => MoVisualRole.Error,
        K8SPodHealth.Pending or K8SPodHealth.NotReady => MoVisualRole.Warning,
        K8SPodHealth.Restarts => MoVisualRole.Info,
        _ => MoVisualRole.Success
    };

    internal static MoVisualRole PhaseRole(K8SPodSummary pod) => pod.Phase.ToLowerInvariant() switch
    {
        "running" => MoVisualRole.Info,
        "succeeded" => MoVisualRole.Success,
        "pending" => MoVisualRole.Warning,
        "failed" => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    internal static string NodeKey(K8SPodSummary pod) => pod.NodeName.Length == 0 ? UNSCHEDULED_NODE : pod.NodeName;
    internal static string ResourceKey(K8SResourceSummary row) => $"{row.ResourceType}/{row.Name}";

    internal static (string Prefix, string Stem) SplitName(string name, string ns) =>
        name.StartsWith(ns + "-", StringComparison.Ordinal) ? (name[..(ns.Length + 1)], name[(ns.Length + 1)..]) : ("", name);

    internal static string ReplicaSuffix(K8SPodSummary pod)
    {
        if (pod.Name == pod.WorkloadName) return string.Empty;
        var prefix = pod.WorkloadName + "-";
        if (pod.Name.StartsWith(prefix, StringComparison.Ordinal))
        {
            var tail = pod.Name[prefix.Length..];
            if (tail.Length > 0 && tail.All(char.IsAsciiDigit)) return "-" + tail;
        }
        var dash = pod.Name.LastIndexOf('-');
        return dash >= 0 && dash < pod.Name.Length - 1 ? "…" + pod.Name[(dash + 1)..] : string.Empty;
    }

    internal static bool NameAllowed(string name, IReadOnlyList<string> keywords) =>
        keywords.Count == 0 || keywords.Any(keyword => name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    internal static bool MatchesWave(K8SResourceSummary row, K8SRolloutWave wave) =>
        IsService(row) ? row.RelatedWorkloads.Any(workload => InRange(workload.LastRestartedAtUtc, wave.Start, wave.End))
            : InRange(row.LastRestartedAtUtc, wave.Start, wave.End);

    private static bool InRange(DateTimeOffset? value, DateTimeOffset start, DateTimeOffset end) =>
        value >= start && value <= end;
}

internal enum K8SWorkloadHealth { Ready, Stopped, PodAlert, Degraded, Unavailable }
internal enum K8SPodHealth { Healthy, Restarts, NotReady, Pending, Error }
