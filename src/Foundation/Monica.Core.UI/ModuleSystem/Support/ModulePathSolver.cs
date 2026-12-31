using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;

namespace Monica.Core.UI.ModuleSystem.Support;

/// <summary>Finds directed Require paths between active modules in one topology.</summary>
internal sealed class ModulePathSolver
{
    internal const int MaxPaths = 80;
    internal const int MaxHops = 10;
    private readonly ILookup<ModuleKey, ModuleKey> _requires;
    private readonly ILookup<ModuleKey, ModuleKey> _dependents;

    internal ModulePathSolver(IReadOnlyList<ModuleDiagnosticsModule> active, ModuleDiagnosticsTopology topology)
    {
        var keys = active.Select(module => module.ModuleKey).ToHashSet();
        var edges = topology.Edges.Where(edge => keys.Contains(edge.SourceModule) && keys.Contains(edge.TargetModule))
            .OrderBy(edge => edge.TargetModule.Id, StringComparer.Ordinal).ToArray();
        _requires = edges.ToLookup(edge => edge.SourceModule, edge => edge.TargetModule);
        _dependents = edges.ToLookup(edge => edge.TargetModule, edge => edge.SourceModule);
        Defaults = ChooseEndpoints(active);
    }

    internal (ModuleKey From, ModuleKey To) Defaults { get; }

    private (ModuleKey, ModuleKey) ChooseEndpoints(IReadOnlyList<ModuleDiagnosticsModule> active)
    {
        if (active.Count < 2)
            return (active.FirstOrDefault()?.ModuleKey ?? default, default);

        var hub = active.MaxBy(module => module.DirectDependentCount)!.ModuleKey;
        ModuleKey? deepest = null;
        ModuleKey? consumer = null;
        (ModuleKey From, ModuleKey To)? alternative = null;
        foreach (var source in active.OrderByDescending(module => module.DependencyDepth))
        {
            var from = source.ModuleKey;
            if (!_requires.Contains(from)) continue;
            consumer ??= from;

            // Prefer a branching shortest family so alternate routes are visible on first open.
            var distances = new Dictionary<ModuleKey, int> { [from] = 0 };
            var pending = new Queue<ModuleKey>();
            pending.Enqueue(from);
            while (pending.TryDequeue(out var current))
            {
                var hops = distances[current] + 1;
                if (hops > MaxHops) continue;
                foreach (var next in _requires[current])
                {
                    if (next == hub) deepest ??= from;
                    if (distances.TryAdd(next, hops)) pending.Enqueue(next);
                    else if (distances[next] == hops) return (from, next);
                    else if (next != from && (alternative is null || next == hub && alternative.Value.To != hub))
                        alternative = (from, next);
                }
            }
        }

        if (alternative is { } multiple) return multiple;
        if (deepest is { } sourceKey) return (sourceKey, hub);
        if (consumer is { } key) return (key, _requires[key].First());
        return (active[0].ModuleKey, active[1].ModuleKey);
    }

    /// <summary>Enumerates shortest lengths first so the result cap can never hide a shorter chain.</summary>
    internal SortedDictionary<int, List<ModuleKey[]>> Find(ModuleKey from, ModuleKey to)
    {
        var groups = new SortedDictionary<int, List<ModuleKey[]>>();
        if (from == to || !_requires.Contains(from) || !_dependents.Contains(to)) return groups;

        // Track the nodes that can still reach the target in exactly n hops. This also prunes
        // disconnected subgraphs without enumerating every partial path through a dense DAG.
        var reachable = new List<HashSet<ModuleKey>> { new() { to } };
        var path = new List<ModuleKey>(MaxHops + 1) { from };
        var count = 0;
        for (var hops = 1; hops <= MaxHops && count < MaxPaths; hops++)
        {
            var layer = reachable[^1].SelectMany(key => _dependents[key]).ToHashSet();
            if (layer.Count == 0) break;
            reachable.Add(layer);
            if (layer.Contains(from)) Visit(from, hops);
        }
        return groups;

        void Visit(ModuleKey current, int remaining)
        {
            if (remaining == 0)
            {
                var length = path.Count - 1;
                if (!groups.TryGetValue(length, out var bucket)) groups[length] = bucket = [];
                bucket.Add([.. path]);
                count++;
                return;
            }

            foreach (var next in _requires[current])
            {
                if (count >= MaxPaths) break;
                if (!reachable[remaining - 1].Contains(next) || path.Contains(next)) continue;
                path.Add(next);
                Visit(next, remaining - 1);
                path.RemoveAt(path.Count - 1);
            }
        }
    }

    internal sealed record Node(ModuleKey Key, int Step, int X, int Y, bool Active, int Count, int FirstPath);
    internal sealed record Edge(Node From, Node To, bool Active);
    internal sealed record Map(int Width, int Height, Node[] Nodes, Edge[] Edges);

    internal const int CardWidth = 164;
    internal const int CardHeight = 58;

    /// <summary>Places one equal-length family in columns, sharing each module once per step.</summary>
    internal static Map Layout(IReadOnlyList<ModuleKey[]> paths, int index)
    {
        const int columnWidth = 216, rowHeight = 82, paddingX = 28, paddingY = 26;
        var selected = paths[index];
        var columns = Enumerable.Range(0, selected.Length)
            .Select(step => paths.Index().GroupBy(entry => entry.Item[step])
                .OrderByDescending(group => group.Key == selected[step])
                .ThenBy(group => group.Key.Id, StringComparer.Ordinal).ToArray()).ToArray();
        var width = 2 * paddingX + (columns.Length - 1) * columnWidth + CardWidth;
        var height = Math.Max(168, 2 * paddingY + (columns.Max(column => column.Length) - 1) * rowHeight + CardHeight);
        var nodes = new Dictionary<(int, ModuleKey), Node>();
        foreach (var (step, column) in columns.Index())
        {
            var top = (height - (column.Length - 1) * rowHeight - CardHeight) / 2;
            foreach (var (row, group) in column.Index())
            {
                nodes[(step, group.Key)] = new(group.Key, step, paddingX + step * columnWidth,
                    top + row * rowHeight, group.Key == selected[step], group.Count(), group.First().Index);
            }
        }

        var edges = new HashSet<Edge>();
        foreach (var path in paths)
        {
            for (var step = 1; step < path.Length; step++)
            {
                var from = nodes[(step - 1, path[step - 1])];
                var to = nodes[(step, path[step])];
                edges.Add(new(from, to, from.Active && to.Active));
            }
        }
        return new(width, height, [.. nodes.Values], [.. edges.OrderBy(edge => edge.Active)]);
    }
}
