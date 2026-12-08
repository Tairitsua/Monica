using Monica.DevOps.K8S.Models;

namespace Monica.DevOps.UI.K8S.State;

/// <summary>Passive circuit-local workspace context. Stores no credentials and owns no provider or dialog work.</summary>
public sealed class K8SNavigationState
{
    /// <summary>Gets or sets the namespace to revalidate on a subsequent inventory visit.</summary>
    public string Namespace { get; set; } = string.Empty;
    /// <summary>Gets or sets the inventory resource kind.</summary>
    public K8SResourceType ResourceType { get; set; } = K8SResourceType.Service;
    /// <summary>Gets or sets the local inventory search.</summary>
    public string Search { get; set; } = string.Empty;
    /// <summary>Gets or sets whether this circuit has an explicit return context.</summary>
    public bool HasContext { get; set; }

    internal K8SWorkspaceContext? Execution { get; set; }
    internal K8SNamespaceInventoryResult? Evidence { get; set; }
    internal IReadOnlySet<string>? ObservedNamespaces { get; set; }
    internal string? InventoryQuery { get; set; }
    internal string? PodsQuery { get; set; }
    internal bool CaptureStale { get; set; }
    internal string? DiscoveryNode { get; set; }
    internal string? DiscoveryUser { get; set; }
    internal K8SOperationOutcome? LatestOperation { get; set; }
}

internal sealed record K8SViewContext(string Namespace, K8SResourceType ResourceType, string Search);

/// <summary>Connection and scope metadata safe to share between workbenches in one circuit.</summary>
internal sealed record K8SWorkspaceContext(string Node, string UserName, K8SExecutionNodeSource NodeSource,
    IReadOnlyList<string> AllowedNamespaces, IReadOnlyList<string> Keywords)
{
    internal static K8SWorkspaceContext From(K8SRuntimeConfig config)
    {
        var target = config.ResolveExecutionTarget();
        return new(target.Address, config.UserName, target.Source, config.NamespaceScope.AsReadOnly(),
            config.SensitiveOperationNameRestrictions.AsReadOnly());
    }
}
