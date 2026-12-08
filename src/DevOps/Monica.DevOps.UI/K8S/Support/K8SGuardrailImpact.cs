using Monica.DevOps.K8S.Models;
using Monica.DevOps.UI.K8S.State;
using static Monica.DevOps.UI.K8S.Support.K8SInventoryPresentation;

namespace Monica.DevOps.UI.K8S.Support;

/// <summary>Applies the draft namespace and name rules to captured topology without contacting Kubernetes.</summary>
internal sealed class K8SGuardrailImpact(K8SNamespaceEvidence evidence, K8SRuntimeConfig draft, K8SWorkspaceContext? active)
{
    private static bool NamespaceAllowed(string ns, IReadOnlyList<string> scope) =>
        scope.Count == 0 || scope.Contains(ns, StringComparer.OrdinalIgnoreCase);

    internal bool InScope { get; } = NamespaceAllowed(evidence.Capture.Namespace, draft.NamespaceScope);
    internal K8SResourceSummary[] AllowedServices { get; } = evidence.Services
        .Where(row => NamespaceAllowed(row.Namespace, draft.NamespaceScope) && NameAllowed(row.Name, draft.SensitiveOperationNameRestrictions)).ToArray();
    internal K8SResourceSummary[] AllowedWorkloads { get; } = evidence.Workloads
        .Where(row => NamespaceAllowed(row.Namespace, draft.NamespaceScope) && NameAllowed(row.Name, draft.SensitiveOperationNameRestrictions)).ToArray();
    internal int ServiceBackedCount => AllowedServices.SelectMany(row => row.RelatedWorkloads)
        .DistinctBy(workload => (workload.Kind, workload.Name, workload.Namespace)).Count();
    internal int ServiceDelta => active is null ? 0 : AllowedServices.Length - evidence.Services
        .Count(row => NamespaceAllowed(row.Namespace, active.AllowedNamespaces) && NameAllowed(row.Name, active.Keywords));
}
