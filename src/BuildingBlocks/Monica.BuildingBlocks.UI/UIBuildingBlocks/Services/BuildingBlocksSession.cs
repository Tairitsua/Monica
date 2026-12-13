using Monica.BuildingBlocks.Models;
using Monica.Core.Results;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.Models;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Services;

// Scoped to the interactive circuit so all three pages share the last successful observation.
internal sealed class BuildingBlocksSession(IBuildingBlocksUiDataSource source)
{
    private Task? _loading;

    internal BuildingBlockDashboardSnapshot? Snapshot { get; private set; }
    internal BuildingBlocksSnapshotIndex Index { get; private set; } = null!;
    internal bool Failed { get; private set; }
    internal bool Busy => _loading is { IsCompleted: false };

    internal Task LoadAsync(bool refresh = false)
    {
        if (Busy)
            return _loading!;

        return Snapshot is not null && !refresh ? Task.CompletedTask : _loading = ReadAsync();
    }

    private async Task ReadAsync()
    {
        // Let the calling view publish its pending state before projecting the in-process catalog.
        await Task.Yield();
        var result = await source.GetDashboardAsync();
        var snapshot = result.Data;
        Failed = result.IsFailure() || snapshot is null;
        if (snapshot is not null && !Failed && !ReferenceEquals(Snapshot, snapshot))
        {
            Index = new(snapshot);
            Snapshot = snapshot;
        }
    }

    internal Task<Result<BuildingBlockDetail>> DetailAsync(string key, CancellationToken cancellationToken)
        => source.GetDetailAsync(key, cancellationToken);
}
