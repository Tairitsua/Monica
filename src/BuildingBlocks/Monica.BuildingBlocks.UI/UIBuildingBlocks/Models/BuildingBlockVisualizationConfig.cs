using Monica.BuildingBlocks.Models;
using MudBlazor;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Models;

/// <summary>Provides the Building Blocks catalog's shared kind and diagnostic appearance.</summary>
public static class BuildingBlockVisualizationConfig
{
    /// <summary>Gets the closest MudBlazor color for the kind's architectural layer.</summary>
    public static Color GetKindMudColor(BuildingBlockKind kind) => BuildingBlockPresentation.Kind(kind).Layer switch
    {
        "app" => Color.Primary,
        "messaging" => Color.Info,
        _ => Color.Secondary
    };

    /// <summary>Gets whether the kind uses a full architecture card.</summary>
    public static bool IsComplexKind(BuildingBlockKind kind) => BuildingBlockPresentation.Kind(kind).Complex;

    /// <summary>Gets the semantic layer color name used by architecture graph marks.</summary>
    public static string GetKindColorRole(BuildingBlockKind kind) => BuildingBlockPresentation.LayerRole(BuildingBlockPresentation.Kind(kind).Layer);

    /// <summary>Gets the Monica icon for the kind.</summary>
    public static string GetKindIcon(BuildingBlockKind kind) => BuildingBlockPresentation.Kind(kind).Icon;

    /// <summary>Gets the highest catalog diagnostic color, or null when there are no alerts.</summary>
    public static string? GetHighestAlertLevel(BuildingBlockSummary unit) => unit.Alerts.Count == 0
        ? null : BuildingBlockPresentation.AlertRole(unit.Alerts.Max(alert => alert.Level));
}
