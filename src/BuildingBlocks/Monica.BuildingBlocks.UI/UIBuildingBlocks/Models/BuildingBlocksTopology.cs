using Monica.BuildingBlocks.Models;
using static Monica.BuildingBlocks.UI.UIBuildingBlocks.Models.BuildingBlockPresentation;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Models;

internal sealed class BuildingBlocksTopology
{
    internal static readonly string[] Modes = ["trace", "layered", "structure", "groups", "force", "chord"];
    internal static readonly string[] Depths = ["1", "2", "3", "all"];
    internal static readonly string[] Directions = ["both", "up", "down"];
    internal const int AutoCompactNodeThreshold = 120;
    internal const int AutoFocusEdgeThreshold = 180;
    private static readonly string[] GroupDimensions = ["kind", "domain", "role", "tag", "owner", "structure"];

    internal BuildingBlocksTopology(BuildingBlocksView view, BuildingBlocksGraphScope? previousScope = null)
    {
        var query = view.Query;
        Focus = view.ByKey.GetValueOrDefault(query["focus"]);
        Mode = Modes.Contains(query["mode"]) ? query["mode"] : Focus is null ? "force" : "trace";
        if (Mode == "trace" && Focus is null)
            Mode = "force";

        Group = GroupOptions.Contains(query["group"]) ? query["group"]
            : Mode == "structure" ? "structure" : GroupOptions.FirstOrDefault() ?? "none";
        Depth = Depths.Contains(query["depth"]) ? query["depth"] : "2";
        Direction = Directions.Contains(query["dir"]) ? query["dir"] : "both";
        Structure = query["slayout"] == "flatRole" ? "flatRole" : "nested";
        var key = BuildingBlocksGraphScope.ScopeKey.Create(view, Mode == "trace", Depth, Direction);
        Scope = previousScope is not null && previousScope.Key == key ? previousScope : new(view, key, Focus);
        Picked = view.ByKey.GetValueOrDefault(query["pick"]) ?? (Mode == "trace" ? Focus : null);
        PickedGroup = query["chord"];
        Density = query["density"] is "compact" or "standard" ? query["density"] : "auto";
        EdgeVisibility = query["edges"] is "focus" or "all" ? query["edges"] : "auto";
        IsCompact = Mode is not ("force" or "chord")
            && (Density == "compact" || (Density != "standard" && Mode != "trace" && Nodes.Count > AutoCompactNodeThreshold));
        IsAutoCompact = IsCompact && Density != "compact";
        FocusEdgesOnly = Mode is not ("trace" or "chord")
            && (EdgeVisibility == "focus" || (EdgeVisibility != "all" && Edges.Count > AutoFocusEdgeThreshold));
    }

    internal string Mode { get; }
    internal string Group { get; }
    internal string Depth { get; }
    internal string Direction { get; }
    internal string Structure { get; }
    internal string Density { get; }
    internal string EdgeVisibility { get; }
    internal bool IsCompact { get; }
    internal bool IsAutoCompact { get; }
    internal bool FocusEdgesOnly { get; }
    internal BuildingBlockSummary? Focus { get; }
    internal BuildingBlockSummary? Picked { get; }
    internal string PickedGroup { get; }
    internal BuildingBlocksGraphScope Scope { get; }
    internal IReadOnlyList<BuildingBlockSummary> Nodes => Scope.Nodes;
    internal IReadOnlyList<GraphEdge> Edges => Scope.Edges;
    internal bool HasCanvasContent => Nodes.Count > 0 && (Mode != "chord" || Edges.Count > 0);
    internal IReadOnlyList<GraphHop> Hops => Scope.Hops;
    internal int Clipped => Scope.Clipped;
    internal int Isolated => Scope.Isolated;
    internal IReadOnlyList<ChordGroupFlow> ChordFlows => Scope.GetChordFlows(Group);

    internal string[] GroupOptions => GroupsForMode(Mode);

    internal static string[] GroupsForMode(string mode) => mode switch
    {
        "layered" => ["none", "structure", "domain", "role", "tag", "owner"],
        "groups" => ["tag", "owner", "domain", "role", "structure"],
        "force" => ["none", "domain", "role", "tag", "owner"],
        "chord" => ["kind", "domain", "role", "tag", "owner"],
        _ => []
    };

    internal static Dictionary<string, string> GroupKeys(BuildingBlockSummary block)
        => GroupDimensions.ToDictionary(dimension => dimension, dimension => GroupKey(block, dimension), StringComparer.Ordinal);

    internal static string GroupKey(BuildingBlockSummary block, string dimension) => dimension switch
    {
        "kind" => block.Kind.ToString(),
        "domain" => DomainBucket(block),
        "tag" => block.PrimaryTag ?? block.Tags.FirstOrDefault() ?? BuildingBlocksView.Untagged,
        "owner" => block.Owner ?? BuildingBlocksView.Unassigned,
        "role" when block.Runtime?.EffectiveRoleId is { } role => "role:" + role,
        _ when block.Structure?.RoleId is { } role => "role:" + role,
        _ when block.Structure?.DomainId is { } domain => "core:" + domain,
        _ when block.Structure?.Tier == BuildingBlockStructuralTier.Host => "host:" + block.Structure.AssemblyName,
        _ => "platform:" + (block.Structure?.AssemblyName ?? "")
    };

    internal sealed record GraphEdge(string Source, string Target, IReadOnlyList<BuildingBlockInvocation> Invocations);
    internal sealed record GraphHop(BuildingBlockSummary Block, int SignedHop, string? Via);
    internal sealed record ChordGroupFlow(string Source, string Target, int Count);
}

/// <summary>The visible population and flow aggregates shared by successive views of the same scope.</summary>
internal sealed class BuildingBlocksGraphScope
{
    private static long _nextDataVersion;
    private readonly Dictionary<string, IReadOnlyList<BuildingBlocksTopology.ChordGroupFlow>> _chordFlows = [];

    internal BuildingBlocksGraphScope(BuildingBlocksView view, ScopeKey key, BuildingBlockSummary? focus)
    {
        Key = key;
        var query = view.Query;
        if (key.IsTrace && focus is { } focal && !query.NoKinds)
        {
            var maximum = key.Depth == "all" ? int.MaxValue : int.Parse(key.Depth, System.Globalization.CultureInfo.InvariantCulture);
            var up = key.Direction == "down" ? [] : view.Trace(focal, upstream: true);
            var down = key.Direction == "up" ? [] : view.Trace(focal, upstream: false);
            var ordered = up.Select(hop => new BuildingBlocksTopology.GraphHop(hop.Block, -hop.Depth, hop.Via))
                .Concat(down.Select(hop => new BuildingBlocksTopology.GraphHop(hop.Block, hop.Depth, hop.Via)))
                .OrderBy(hop => Math.Abs(hop.SignedHop)).ThenBy(hop => hop.SignedHop)
                .DistinctBy(hop => hop.Block.Key).ToArray();
            Clipped = ordered.Count(hop => Math.Abs(hop.SignedHop) > maximum);
            Hops = ordered.Where(hop => Math.Abs(hop.SignedHop) <= maximum && query.Includes(hop.Block.Kind))
                .Prepend(new BuildingBlocksTopology.GraphHop(focal, 0, null)).ToArray();
            Nodes = Hops.Select(hop => hop.Block).ToArray();
        }
        else
        {
            var connected = view.ByKey.ContainsKey(key.Connected) ? view.Connected(key.Connected) : null;
            Nodes = query.NoKinds ? [] : (connected ?? view.Filtered()).Where(record => !key.HideIso || Degree(record) != 0).ToArray();
        }

        VisibleKeys = Nodes.Select(block => block.Key).ToHashSet(StringComparer.Ordinal);
        Edges = Nodes.SelectMany(block => block.Dependencies.Where(edge => VisibleKeys.Contains(edge.Key))
            .Select(edge => new BuildingBlocksTopology.GraphEdge(block.Key, edge.Key, edge.Invocations))).ToArray();
        Isolated = Nodes.Count(block => Degree(block) == 0);
        Hub = Nodes.Where(block => Degree(block) > 0).MaxBy(block => (Degree(block), block.DependedByCount));
    }

    internal ScopeKey Key { get; }
    internal long DataVersion { get; } = Interlocked.Increment(ref _nextDataVersion);
    internal IReadOnlyList<BuildingBlockSummary> Nodes { get; }
    internal IReadOnlyList<BuildingBlocksTopology.GraphEdge> Edges { get; }
    internal IReadOnlyList<BuildingBlocksTopology.GraphHop> Hops { get; } = [];
    internal int Clipped { get; }
    internal int Isolated { get; }
    internal BuildingBlockSummary? Hub { get; }
    internal IReadOnlySet<string> VisibleKeys { get; }

    internal IReadOnlyList<BuildingBlocksTopology.ChordGroupFlow> GetChordFlows(string dimension)
    {
        if (_chordFlows.TryGetValue(dimension, out var flows))
            return flows;
        var groups = Nodes.ToDictionary(block => block.Key, block => BuildingBlocksTopology.GroupKey(block, dimension), StringComparer.Ordinal);
        return _chordFlows[dimension] = Edges.GroupBy(edge => (Source: groups[edge.Source], Target: groups[edge.Target]))
            .Select(flow => new BuildingBlocksTopology.ChordGroupFlow(flow.Key.Source, flow.Key.Target, flow.Count()))
            .OrderByDescending(flow => flow.Count).ToArray();
    }

    // View-only URL fields deliberately do not participate in population identity.
    internal readonly record struct ScopeKey(BuildingBlockDashboardSnapshot Snapshot, bool IsTrace,
        string FocusKey, string Depth, string Direction, string Connected, string Search, string Kinds,
        string Layer, string Tier, string Domain, string Role, string Tag, string Owner, string Runtime,
        string Dimension, string Gap, bool Deps, bool Alerts, string Sort, bool HideIso)
    {
        internal static ScopeKey Create(BuildingBlocksView view, bool isTrace, string depth, string direction)
        {
            var q = view.Query;
            return new(view.Snapshot, isTrace, q["focus"], depth, direction, q["connected"], q["q"], q["kinds"],
                q["layer"], q["tier"], q["domain"], q["role"], q["tag"], q["owner"], q["runtime"],
                q["dim"], q["gap"], q.IsOn("deps"), q.IsOn("alerts"), q["sort"], q.IsOn("hideIso"));
        }
    }
}
