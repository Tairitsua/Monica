using Monica.BuildingBlocks.Models;
using Monica.Core.ApplicationRoles;
using static Monica.BuildingBlocks.UI.UIBuildingBlocks.Models.BuildingBlockPresentation;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Models;

/// <summary>Read-only lookup and statistics for one captured dashboard instance.</summary>
internal sealed class BuildingBlocksSnapshotIndex(BuildingBlockDashboardSnapshot snapshot)
{
    internal IReadOnlyDictionary<string, BuildingBlockSummary> ByKey { get; } =
        snapshot.Blocks.ToDictionary(block => block.Key, StringComparer.Ordinal);
    internal ILookup<string, BuildingBlockSummary> Incoming { get; } = snapshot.Blocks
        .SelectMany(block => block.Dependencies.Select(edge => (edge.Key, Block: block)))
        .ToLookup(item => item.Key, item => item.Block, StringComparer.Ordinal);
    internal int Faulted { get; } = snapshot.Roles.Count(role => role.Status == RoleHealthStatus.Faulted);
    internal int Degraded { get; } = snapshot.Roles.Count(role => role.Status == RoleHealthStatus.Degraded);
    internal int Inactive { get; } = snapshot.Roles.Count(role => role.Status == RoleHealthStatus.Inactive);
    internal int Working { get; } = snapshot.Blocks.Count(block => block.Runtime?.IsWorkingInCurrentHost == true);
    internal int Remote { get; } = snapshot.Blocks.Count(block => block.Runtime?.Status == BuildingBlockRuntimeStatus.Inactive);
    internal bool HasRuntime { get; } = snapshot.Blocks.Any(block => block.Runtime?.Status is not (null or BuildingBlockRuntimeStatus.NotApplicable));
    internal int Complete { get; } = snapshot.Blocks.Count(block => Coverage.All(kind => Covered(block, kind)));
    internal BuildingBlockSummary? Hub { get; } = snapshot.Blocks.Where(block => Degree(block) > 0).MaxBy(Degree);
}
