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

    internal BuildingBlocksTopology(BuildingBlocksView view)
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
        var connected = view.ByKey.ContainsKey(query["connected"]) ? view.Connected(query["connected"]) : null;
        var scope = query.NoKinds ? [] : (connected ?? view.Filtered()).Where(record => !query.IsOn("hideIso") || Degree(record) != 0).ToArray();

        if (Mode == "trace" && Focus is { } focal && !query.NoKinds)
        {
            var maximum = Depth == "all" ? int.MaxValue : int.Parse(Depth, System.Globalization.CultureInfo.InvariantCulture);
            var up = Direction == "down" ? [] : view.Trace(focal, upstream: true);
            var down = Direction == "up" ? [] : view.Trace(focal, upstream: false);
            var ordered = up.Select(hop => new GraphHop(hop.Block, -hop.Depth, hop.Via))
                .Concat(down.Select(hop => new GraphHop(hop.Block, hop.Depth, hop.Via)))
                .OrderBy(hop => Math.Abs(hop.SignedHop)).ThenBy(hop => hop.SignedHop)
                .DistinctBy(hop => hop.Block.Key).ToArray();
            Clipped = ordered.Count(hop => Math.Abs(hop.SignedHop) > maximum);
            Hops = ordered.Where(hop => Math.Abs(hop.SignedHop) <= maximum && query.Includes(hop.Block.Kind))
                .Prepend(new GraphHop(focal, 0, null)).ToArray();
            scope = Hops.Select(hop => hop.Block).ToArray();
        }

        Nodes = scope;
        var visible = scope.Select(block => block.Key).ToHashSet(StringComparer.Ordinal);
        Edges = scope.SelectMany(block => block.Dependencies.Where(edge => visible.Contains(edge.Key))
            .Select(edge => new GraphEdge(block.Key, edge.Key, edge.Invocations))).ToArray();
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
    internal IReadOnlyList<BuildingBlockSummary> Nodes { get; }
    internal IReadOnlyList<GraphEdge> Edges { get; }
    internal bool HasCanvasContent => Nodes.Count > 0 && (Mode != "chord" || Edges.Count > 0);
    internal IReadOnlyList<GraphHop> Hops { get; } = [];
    internal int Clipped { get; }
    internal int Isolated => Nodes.Count(block => Degree(block) == 0);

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
}
