using Monica.Core.Modularity.Diagnostics.Models;

namespace Monica.Core.UI.ModuleSystem.Support;

internal enum ModuleCostMetric { Total, Serial, Parallel }

internal readonly record struct ModuleCostTile(
    ModuleDiagnosticsModule Module, double Value, double X, double Y, double Width, double Height);

/// <summary>Partitions the measured canvas along the longer axis, preserving the share of each positive cost.</summary>
internal static class ModuleCostTreemapLayout
{
    internal static ModuleCostTile[] Partition(
        IEnumerable<ModuleDiagnosticsModule> modules, ModuleCostMetric metric, double width, double height)
    {
        if (width <= 0 || height <= 0) return [];
        var tiles = modules.Where(module => module.IsActive)
            .Select(module => new ModuleCostTile(module, metric switch
            {
                ModuleCostMetric.Serial => module.SerialCallbackDurationMs,
                ModuleCostMetric.Parallel => module.StartupWorkDurationMs,
                _ => ModuleWorkbenchEvidence.Cost(module)
            }, 0, 0, 0, 0))
            .Where(tile => tile.Value > 0)
            .OrderByDescending(tile => tile.Value)
            .ThenBy(tile => tile.Module.TypeName, StringComparer.Ordinal)
            .ToArray();
        if (tiles.Length > 0) Divide(tiles, 0, 0, width, height);
        return tiles;
    }

    private static void Divide(Span<ModuleCostTile> tiles, double x, double y, double width, double height)
    {
        if (tiles.Length == 1)
        {
            tiles[0] = tiles[0] with { X = x, Y = y, Width = width, Height = height };
            return;
        }

        var total = 0d;
        foreach (var tile in tiles) total += tile.Value;
        var split = 1;
        var left = tiles[0].Value;
        while (split < tiles.Length - 1 && Math.Abs(total / 2 - left - tiles[split].Value) < Math.Abs(total / 2 - left))
            left += tiles[split++].Value;

        if (width >= height)
        {
            var cut = width * left / total;
            Divide(tiles[..split], x, y, cut, height);
            Divide(tiles[split..], x + cut, y, width - cut, height);
        }
        else
        {
            var cut = height * left / total;
            Divide(tiles[..split], x, y, width, cut);
            Divide(tiles[split..], x, y + cut, width, height - cut);
        }
    }
}
