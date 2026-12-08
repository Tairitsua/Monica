using Microsoft.AspNetCore.Components;
using Monica.Core.Results;
using Monica.DevOps.K8S.Models;
using Monica.DevOps.UI.K8S.State;
using Monica.DevOps.UI.K8S.Support;
using Monica.UI.Shared.Components.Visual;
using static Monica.DevOps.UI.K8S.Support.K8SInventoryPresentation;

namespace Monica.DevOps.UI.K8S.Components;

/// <summary>URL-addressable resource and Pod evidence in one shared side sheet.</summary>
public partial class K8SResourceInspector : IAsyncDisposable
{
    [CascadingParameter] public K8SInventoryWorkbench Workspace { get; set; } = null!;
    private readonly HashSet<Task> _admitted = [];
    private CancellationTokenSource? _read;
    private (string Namespace, string Name, K8SResourceType? Type, DateTimeOffset Capture)? _readKey;
    private string? _description;
    private string? _describeError;
    private bool _describeBusy;
    private bool _disposed;
    private K8SInventoryOperation? _launch;

    private string ResourceId => Workspace.Query("inspect");
    private string PodName => Workspace.Query("pod");
    private bool Open => ResourceId.Length > 0 || PodName.Length > 0;
    private bool OperationPending => _launch.HasValue;
    private K8SResourceSummary? Resource => ResourceId.Length == 0 ? null :
        Workspace.Evidence?.Capture.Items.FirstOrDefault(row => ResourceKey(row) == ResourceId);
    private K8SPodSummary? Pod => PodName.Length == 0 ? null :
        Workspace.Evidence?.Pods.FirstOrDefault(pod => pod.Name == PodName);
    private int ActiveTab => Workspace.Query("tab") switch
    {
        "describe" => PodName.Length > 0 ? 1 : 2,
        "pods" when PodName.Length == 0 => 1,
        _ => 0
    };

    private void ChangeTab(int index)
    {
        if (_disposed || !Open || index == ActiveTab) return;
        Workspace.Set(false, ("tab", index == 0 ? null : PodName.Length > 0 || index == 2 ? "describe" : "pods"));
    }
    private void DrillDown(string podName) => Workspace.Set(true, ("pod", podName), ("tab", null));
    private void Back() => Workspace.Set(false, ("pod", null), ("tab", "pods"));
    private void SelectResource(string identity) => Workspace.Set(true, ("inspect", identity), ("pod", null), ("tab", null));
    private static string Missing(string value) => value.Length == 0 ? "—" : value;
    private string NodeLabel(K8SPodSummary pod) => pod.NodeName.Length > 0 ? pod.NodeName : L["Workspace:PlacementUnscheduled"];

    private string RestoreLabel(K8SResourceSummary row) => PreviousReplicas(row) is { } previous
        ? $"{L["Workspace:ActScaleUp"]} ({L["Workspace:InspPrevReplicasHint", previous]})"
        : L["Workspace:ActScaleUp"];

    private async Task RunOperationAsync(K8SResourceSummary row, K8SInventoryOperation operation)
    {
        if (_launch.HasValue || !Workspace.CanUse(row)) return;
        _launch = operation;
        try { await Workspace.OperateAsync(operation, K8SOperationScope.Single, row); }
        finally { _launch = null; }
    }

    protected override Task OnParametersSetAsync() => ReadDescribeAsync();

    private Task RetryDescribeAsync()
    {
        _readKey = null;
        return ReadDescribeAsync();
    }

    private Task ReadDescribeAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (Workspace.Query("tab") != "describe" || Workspace.Evidence is not { } evidence)
        {
            _read?.Cancel();
            _readKey = null;
            return Task.CompletedTask;
        }

        var resource = PodName.Length == 0 ? Resource : null;
        var pod = Pod;
        if (resource is null && pod is null) return Task.CompletedTask;
        var key = (evidence.Capture.Namespace, pod?.Name ?? resource!.Name, resource?.ResourceType, evidence.Capture.FetchedAtUtc);
        if (_readKey == key) return Task.CompletedTask;
        _readKey = key;
        _read?.Cancel();
        _description = _describeError = null;
        if (!Workspace.Visit.ContextMatchesNamespaceCapture || !Workspace.Visit.NamespaceExists || !Workspace.Visit.CaptureMatchesConnection)
        {
            _describeBusy = false;
            _describeError = L["Workspace:DescribeRetained"];
            return Task.CompletedTask;
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Workspace.Visit.CancellationToken);
        _read = cancellation;
        _describeBusy = true;
        _admitted.RemoveWhere(task => task.IsCompleted);
        var task = CollectAsync();
        _admitted.Add(task);
        return task;

        async Task CollectAsync()
        {
            var token = cancellation.Token;
            try
            {
                bool failed;
                string? message;
                string? text;
                if (resource is not null)
                {
                    var response = await Facade.DescribeResourceAsync(resource.Namespace, resource.ResourceType, resource.Name, token);
                    failed = response.IsFailure();
                    message = response.Message;
                    text = response.Data?.DescriptionText;
                }
                else
                {
                    var response = await Facade.DescribePodAsync(pod!.Namespace, pod.Name, token);
                    failed = response.IsFailure();
                    message = response.Message;
                    text = response.Data?.DescriptionText;
                }
                if (!token.IsCancellationRequested)
                {
                    if (failed) _describeError = message ?? L["Workspace:DescribeFailed"].Value;
                    else _description = text;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_read, cancellation))
                {
                    _read = null;
                    _describeBusy = false;
                }
                cancellation.Dispose();
            }
        }
    }

    private IReadOnlyList<(string Label, string Value, MoVisualRole Role, string? Note)> PodFacts(K8SPodSummary pod) =>
    [
        (L["Workspace:PodColPhase"], pod.PhaseDisplay, PhaseRole(pod), null),
        (L["Workspace:PodColReady"], pod.ReadyDisplay, pod.IsReady ? MoVisualRole.Success : MoVisualRole.Warning,
            L[pod.IsReady ? "Workspace:PodReadyLabel" : "Workspace:PodNotReadyLabel"]),
        (L["Workspace:PodColRestarts"], pod.RestartCount.ToString(), pod.RestartCount > 0 ? MoVisualRole.Info : MoVisualRole.Neutral, null),
        (L["Workspace:PodColPlacement"], NodeLabel(pod), pod.NodeName.Length > 0 ? MoVisualRole.Neutral : MoVisualRole.Warning, Missing(pod.PodIp))
    ];

    private IReadOnlyList<(string Label, string Value, MoVisualRole Role, string? Note)> ResourceFacts(K8SResourceSummary row)
    {
        if (IsService(row))
            return
            [
                (L["Workspace:ColExposure"], L[$"Workspace:ExpLabels:{Exposure(row)}"], ExposureRole(Exposure(row)), null),
                (L["Workspace:InspClusterIp"], Missing(row.ClusterIp), MoVisualRole.Neutral, null),
                (L["Workspace:ColPorts"], $"{row.Ports.Count} / {row.Ports.Count(port => port.NodePort.HasValue)}",
                    row.Ports.Any(port => port.NodePort.HasValue) ? MoVisualRole.Info : MoVisualRole.Neutral, null),
                (L["Workspace:ColRestarted"], Time.Format(row.LastRestartedAtUtc), MoVisualRole.Neutral,
                    row.RelatedWorkloads.Count > 0 ? L["Workspace:WorkloadCount", row.RelatedWorkloads.Count] : L["Workspace:UnboundText"])
            ];
        var issues = row.RelatedPods.Count(pod => pod.HasIssue);
        var label = WorkloadHealth(row) switch
        {
            K8SWorkloadHealth.Stopped => "Workspace:StateStopped",
            K8SWorkloadHealth.Unavailable => "Workspace:StateUnavailable",
            K8SWorkloadHealth.Degraded => "Workspace:StateDegraded",
            _ => "Workspace:StateReady"
        };
        return
        [
            (L["Workspace:RevColCurrent"], $"{row.ReadyReplicas} / {row.DesiredReplicas}", HealthRole(row),
                PreviousReplicas(row) is { } previous ? L["Workspace:InspPrevReplicasHint", previous].Value : null),
            (L["Workspace:ColReplicas"], L[label], HealthRole(row),
                issues > 0 ? L["Workspace:BadgePodIssue", issues].Value : row.RestartCount > 0 ? L["Workspace:BadgeRestarts", row.RestartCount].Value : null),
            (L["Workspace:ColRestarted"], Time.Format(row.LastRestartedAtUtc), MoVisualRole.Neutral, null),
            (L["Workspace:InspRelatedServices"], row.RelatedServices.Count.ToString(),
                IsOrphan(row) ? MoVisualRole.Neutral : MoVisualRole.Info, IsOrphan(row) ? L["Workspace:BadgeOrphan"].Value : null)
        ];
    }

    private string? FooterNote(K8SResourceSummary row)
    {
        if (!Workspace.Visit.ContextMatchesNamespaceCapture || !Workspace.Visit.NamespaceExists || !Workspace.Visit.CaptureMatchesConnection) return L["Workspace:InspFooterMissingNs"];
        if (!NameAllowed(row.Name, Workspace.Keywords)) return L["Workspace:InspectorGuarded", string.Join(", ", Workspace.Keywords)];
        if (IsService(row)) return L["Workspace:InspectorServiceScope", row.RelatedWorkloads.Count];
        if (row.ResourceType == K8SResourceType.DaemonSet) return L["Workspace:InspFooterDaemonScope"];
        if (IsOrphan(row)) return L["Workspace:InspFooterOrphanScope"];
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _read?.Cancel();
        await Task.WhenAll(_admitted);
    }
}
