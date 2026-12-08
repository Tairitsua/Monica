using Monica.DevOps.K8S.Models;
using static Monica.DevOps.UI.K8S.Support.K8SInventoryPresentation;

namespace Monica.DevOps.UI.K8S.Support;

/// <summary>Derived views of one complete namespace capture, shared by both operational workbenches.</summary>
internal sealed class K8SNamespaceEvidence
{
    internal K8SNamespaceEvidence(K8SNamespaceInventoryResult capture)
    {
        Capture = capture;
        Services = capture.Items.Where(IsService).ToArray();
        Workloads = capture.Items.Where(row => !IsService(row))
            .OrderByDescending(WorkloadHealth).ThenBy(row => row.Name, StringComparer.Ordinal).ToArray();
        Pods = Workloads.SelectMany(row => row.RelatedPods).DistinctBy(pod => pod.Name)
            .OrderByDescending(PodHealth).ThenByDescending(pod => pod.RestartCount)
            .ThenBy(pod => pod.Name, StringComparer.Ordinal).ToArray();
        Lanes = Pods.GroupBy(NodeKey).OrderByDescending(lane => lane.Key == UNSCHEDULED_NODE)
            .ThenBy(lane => lane.Key, StringComparer.Ordinal)
            .Select(lane => new K8SNodeLane(lane.Key, lane.ToArray())).ToArray();
        Waves = BuildWaves(Workloads);
        PodAttention = Pods.Count(pod => PodHealth(pod) != K8SPodHealth.Healthy);
        WorkloadAttention = Workloads.Count(row => WorkloadHealth(row) >= K8SWorkloadHealth.PodAlert);
        Orphans = Workloads.Count(IsOrphan);
    }

    internal K8SNamespaceInventoryResult Capture { get; }
    internal K8SResourceSummary[] Services { get; }
    internal K8SResourceSummary[] Workloads { get; }
    internal K8SPodSummary[] Pods { get; }
    internal K8SNodeLane[] Lanes { get; }
    internal K8SRolloutWave[] Waves { get; }
    internal int PodAttention { get; }
    internal int WorkloadAttention { get; }
    internal int Orphans { get; }

    private static K8SRolloutWave[] BuildWaves(IEnumerable<K8SResourceSummary> workloads)
    {
        var ordered = workloads.Where(row => row.LastRestartedAtUtc.HasValue)
            .OrderByDescending(row => row.LastRestartedAtUtc).ToArray();
        var waves = new List<K8SRolloutWave>();
        for (var i = 0; i < ordered.Length;)
        {
            var first = i;
            var end = ordered[i].LastRestartedAtUtc!.Value;
            do { i++; } while (i < ordered.Length && end - ordered[i].LastRestartedAtUtc!.Value <= TimeSpan.FromMinutes(2));
            waves.Add(new(ordered[i - 1].LastRestartedAtUtc!.Value, end, ordered[first..i]));
        }
        return waves.ToArray();
    }
}

internal sealed record K8SRolloutWave(DateTimeOffset Start, DateTimeOffset End, K8SResourceSummary[] Rows)
{
    internal string Id => FormattableString.Invariant($"{Start.ToUnixTimeMilliseconds()}-{End.ToUnixTimeMilliseconds()}");
}

internal sealed record K8SNodeLane(string Key, K8SPodSummary[] Pods)
{
    internal bool Unscheduled => Key == UNSCHEDULED_NODE;
    internal int Alerts => Pods.Count(pod => PodHealth(pod) != K8SPodHealth.Healthy);
}
