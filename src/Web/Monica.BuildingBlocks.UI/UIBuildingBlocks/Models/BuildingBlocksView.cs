using Microsoft.AspNetCore.Components;
using Monica.BuildingBlocks.Models;
using Monica.Core.ApplicationRoles;
using Monica.BuildingBlocks.UI.Pages;
using static Monica.BuildingBlocks.UI.UIBuildingBlocks.Models.BuildingBlockPresentation;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Models;

internal sealed class BuildingBlocksView(NavigationManager navigation, string path, BuildingBlockDashboardSnapshot snapshot)
{
    internal const string Unassigned = "__unassigned__";
    internal const string Untagged = "__untagged__";
    internal const string RoleDependenciesUrl = "/service-discovery-manage/dependencies?granularity=role";
    internal const string DependenciesUrl = RoleDependenciesUrl + "&routing=remote";

    internal BuildingBlockDashboardSnapshot Snapshot { get; } = snapshot;
    internal BuildingBlockQueryState Query { get; } = BuildingBlockQueryState.Read(navigation, path == UIBuildingBlocksCatalogPage.PAGE_URL);
    internal bool IsOverview => path == UIBuildingBlocksPage.PAGE_URL;
    internal bool IsGraph => path == UIBuildingBlocksGraphPage.PAGE_URL;
    internal IReadOnlyList<BuildingBlockSummary> Blocks => Snapshot.Blocks;
    internal IReadOnlyList<BuildingBlockKindStatistics> Kinds => Snapshot.Kinds;
    internal IReadOnlyDictionary<string, BuildingBlockSummary> ByKey { get; } = snapshot.Blocks.ToDictionary(block => block.Key, StringComparer.Ordinal);
    internal ILookup<string, BuildingBlockSummary> Incoming { get; } = snapshot.Blocks
        .SelectMany(block => block.Dependencies.Select(edge => (edge.Key, Block: block))).ToLookup(item => item.Key, item => item.Block, StringComparer.Ordinal);
    internal int Faulted => Snapshot.Roles.Count(role => role.Status == RoleHealthStatus.Faulted);
    internal int Degraded => Snapshot.Roles.Count(role => role.Status == RoleHealthStatus.Degraded);
    internal int Inactive => Snapshot.Roles.Count(role => role.Status == RoleHealthStatus.Inactive);
    internal int Working => Blocks.Count(block => block.Runtime?.IsWorkingInCurrentHost == true);
    internal int Remote => Blocks.Count(block => block.Runtime?.Status == BuildingBlockRuntimeStatus.Inactive);
    internal bool HasRuntime => Blocks.Any(block => block.Runtime?.Status is not (null or BuildingBlockRuntimeStatus.NotApplicable));
    internal int Complete => Blocks.Count(block => Coverage.All(kind => Covered(block, kind)));
    internal BuildingBlockSummary? Hub => Blocks.Where(block => Degree(block) > 0).MaxBy(Degree);
    internal IEnumerable<BuildingBlockInvocation> Invocations => Blocks.SelectMany(block => block.Dependencies).SelectMany(reference => reference.Invocations);
    internal IEnumerable<BuildingBlockKindStatistics> LayerKinds(string layer) => Kinds.Where(kind => Kind(kind.Kind).Layer == layer);

    internal string Link(string route, params (string Key, string? Value)[] changes)
        => Query.Link(route, route == path, changes);

    internal string Here(params (string Key, string? Value)[] changes) => Link(path, changes);
    internal void Change(params (string Key, string? Value)[] changes) => Go(false, changes);
    internal void Replace(params (string Key, string? Value)[] changes) => Go(true, changes);

    private void Go(bool replace, (string Key, string? Value)[] changes)
        => navigation.NavigateTo(Here(changes), new NavigationOptions { ReplaceHistoryEntry = replace });

    internal void SetFilter(string key, string? value) => Change((key, value), ("page", null), ("connected", null));
    internal void Toggle(string key)
    {
        var value = Query.IsOn(key) ? null : "1";
        if (key is "deps" or "alerts") SetFilter(key, value);
        else Change((key, value));
    }
    internal void ToggleFacet(string key, string value) => SetFilter(key, Query[key] == value ? null : value);
    internal void Search(string? text) => Replace(("q", text), ("page", null), ("connected", null));

    internal void SelectKinds(string? value) => Change(("kinds", value), ("layer", null), ("page", null), ("connected", null));

    internal void ToggleKind(BuildingBlockKind kind)
    {
        var selection = Kinds.Select(item => item.Kind).Where(Query.Includes).ToHashSet();
        if (!selection.Add(kind))
            selection.Remove(kind);
        SelectKinds(BuildingBlockQueryState.EncodeKinds(selection, Kinds.Count));
    }

    internal void ChooseLayer(string layer)
    {
        var layerKinds = LayerKinds(layer).Select(item => item.Kind).ToArray();
        var onlyLayer = Kinds.Count(item => Query.Includes(item.Kind)) == layerKinds.Length && layerKinds.All(Query.Includes);
        SelectKinds(onlyLayer ? null : BuildingBlockQueryState.EncodeKinds(layerKinds, Kinds.Count));
    }

    internal void Reset()
        => Change(BuildingBlockQueryState.Filters.Concat(["page", "connected", "hideIso", "cross"]).Select(key => (key, (string?)null)).ToArray());

    internal void Inspect(string? key)
    {
        if (key is null) Replace(("inspect", null), ("tab", null));
        else Change(("inspect", key), ("tab", null));
    }

    internal IReadOnlyList<BuildingBlockSummary> Filtered(bool backlog = false)
    {
        if (backlog)
            return Snapshot.CoverageGaps.Select(gap => gap.BuildingBlock).Where(Matches).ToArray();

        var matches = Blocks.Where(Matches);
        return (Query["sort"] switch
        {
            "title" => matches.OrderBy(block => block.Title, StringComparer.CurrentCultureIgnoreCase),
            "keyAsc" => matches.OrderBy(block => block.Key, StringComparer.Ordinal),
            "keyDesc" => matches.OrderByDescending(block => block.Key, StringComparer.Ordinal),
            "depsDesc" => matches.OrderByDescending(block => block.Dependencies.Count).ThenBy(block => block.Title),
            "dependedDesc" => matches.OrderByDescending(block => block.DependedByCount).ThenBy(block => block.Title),
            _ => matches.OrderByDescending(block => block.Alerts.Any(alert => alert.Level == EAlertLevel.Error))
                .ThenByDescending(block => block.Alerts.Any(alert => alert.Level == EAlertLevel.Warning))
                .ThenByDescending(Missing).ThenBy(block => block.Title, StringComparer.CurrentCultureIgnoreCase)
        }).ToArray();
    }

    internal static int Missing(BuildingBlockSummary block) => Coverage.Count(kind => !Covered(block, kind));

    internal static bool ContainsText(BuildingBlockSummary block, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        return new[] { block.Title, block.Key, block.Description, block.Owner, block.Structure?.DomainId,
                block.Structure?.AssemblyName, block.Structure?.PublishedDomainId, block.Runtime?.EffectiveRoleId }
            .Concat(block.Tags).Any(value => value?.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase) == true);
    }

    private bool Matches(BuildingBlockSummary block)
    {
        var runtime = block.Runtime;
        var owner = block.Owner ?? Unassigned;
        return Query.Includes(block.Kind) && ContainsText(block, Query["q"])
            && Is("layer", Kind(block.Kind).Layer) && Is("tier", TierId(block.Structure?.Tier))
            && (Is("domain", DomainBucket(block)) || Is("domain", block.Structure?.PublishedDomainId))
            && (Is("role", runtime?.EffectiveRoleId) || Is("role", block.Structure?.RoleId))
            && (Query["tag"].Length == 0 || (block.Tags.Count == 0 && Query["tag"] == Untagged)
                || block.Tags.Contains(Query["tag"], StringComparer.OrdinalIgnoreCase))
            && Is("owner", owner)
            && MatchesRuntime(block, Query["runtime"])
            && (Query["gap"] switch
            {
                "complete" => Missing(block) == 0,
                "incomplete" => Missing(block) > 0,
                var gap when Enum.TryParse<BuildingBlockCoverageKind>(gap, true, out var dimension) => !Covered(block, dimension),
                _ => true
            })
            && (!Enum.TryParse<BuildingBlockCoverageKind>(Query["dim"], true, out var selected) || !Covered(block, selected))
            && (!Query.IsOn("deps") || Degree(block) > 0)
            && (!Query.IsOn("alerts") || block.Alerts.Count > 0);
    }

    internal static bool MatchesRuntime(BuildingBlockSummary block, string selection)
    {
        var runtime = block.Runtime;
        return selection switch
        {
            "" or "all" => true,
            "working" => runtime?.IsWorkingInCurrentHost == true,
            "runOnRole" => runtime?.RequiredRole is not null || block.Dependencies.Any(edge => edge.Invocations.Any(invocation => invocation.RequiredRole is not null)),
            "remoteHttp" => runtime?.IsLocallyAvailable == false || runtime is { RequiredRole: not null, Status: BuildingBlockRuntimeStatus.Inactive }
                || block.Dependencies.Any(edge => edge.Invocations.Any(invocation => invocation.Route is BuildingBlockInvocationRoute.RemoteRunOnRole or BuildingBlockInvocationRoute.RemoteArtifact)),
            "issue" => runtime?.Status is BuildingBlockRuntimeStatus.Faulted or BuildingBlockRuntimeStatus.Degraded,
            "shared" => runtime?.Status is BuildingBlockRuntimeStatus.Shared or BuildingBlockRuntimeStatus.HostActive,
            var status => string.Equals(runtime?.Status.ToString(), status, StringComparison.OrdinalIgnoreCase)
        };
    }

    private bool Is(string field, string? value)
        => Query[field].Length == 0 || string.Equals(Query[field], value, StringComparison.OrdinalIgnoreCase);

    internal IReadOnlyList<BuildingBlockSummary> Connected(string focus)
    {
        if (!ByKey.TryGetValue(focus, out var start))
            return [];

        var visited = new HashSet<string>(StringComparer.Ordinal) { focus };
        var queue = new Queue<BuildingBlockSummary>();
        var connected = new List<BuildingBlockSummary>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var block))
        {
            connected.Add(block);
            foreach (var key in block.Dependencies.Select(edge => edge.Key).Concat(Incoming[block.Key].Select(source => source.Key)))
                if (ByKey.TryGetValue(key, out var related) && visited.Add(key))
                    queue.Enqueue(related);
        }

        return connected;
    }

    internal IReadOnlyList<BuildingBlockHop> Trace(BuildingBlockSummary focus, bool upstream)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { focus.Key };
        var queue = new Queue<BuildingBlockHop>();
        var result = new List<BuildingBlockHop>();
        queue.Enqueue(new(focus, 0, null));
        while (queue.TryDequeue(out var item))
        {
            var neighbors = upstream ? Incoming[item.Block.Key] : item.Block.Dependencies.Select(edge => ByKey.GetValueOrDefault(edge.Key)).OfType<BuildingBlockSummary>();
            foreach (var neighbor in neighbors)
            {
                if (!visited.Add(neighbor.Key))
                    continue;
                var hop = new BuildingBlockHop(neighbor, item.Depth + 1, item.Block.Key);
                result.Add(hop);
                queue.Enqueue(hop);
            }
        }

        return result;
    }
}

internal sealed record BuildingBlockHop(BuildingBlockSummary Block, int Depth, string? Via);
