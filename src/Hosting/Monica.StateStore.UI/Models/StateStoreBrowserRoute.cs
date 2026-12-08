namespace Monica.StateStore.UI.Models;

/// <summary>Committed Data browser state read from the route. Unsubmitted input stays in the explorer.</summary>
public sealed record StateStoreBrowserRoute(string? Provider, string? Query, string? Mode, string? Key,
    string? Namespace, string? Filter, string? View, string? Inspect, string? Tab);
