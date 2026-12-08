using Microsoft.Extensions.Localization;

namespace Monica.BuildingBlocks.UI.Localization;

internal static class BuildingBlocksWorkbenchText
{
    internal static string Workbench(this IStringLocalizer<BuildingBlocksResource> localizer, string key, params object[] values)
    {
        var path = key.Split(':');
        var resourceKey = path.Length switch
        {
            1 => $"Workbench:{path[0]}",
            2 => $"Workbench:{path[0]}:{path[1]}",
            3 => $"Workbench:{path[0]}:{path[1]}:{path[2]}",
            _ => throw new ArgumentException("A workbench string has up to three path segments.", nameof(key))
        };
        return values.Length == 0 ? localizer[resourceKey].Value : localizer[resourceKey, values].Value;
    }
}
