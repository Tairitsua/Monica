using Microsoft.Extensions.Logging;
using Monica.Core.UI.UIObservableInstance.Models;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.UIObservableInstance.Support;

/// <summary>
/// Provides shared UI display metadata for observable instance health and log states.
/// </summary>
public static class ObservableInstanceDisplayMapping
{
    /// <summary>Gets the Console role representing a mapped log level.</summary>
    public static MoVisualRole GetLogLevelRole(LogLevel? level) => level switch
    {
        LogLevel.Information => MoVisualRole.Info,
        LogLevel.Warning => MoVisualRole.Warning,
        LogLevel.Error or LogLevel.Critical => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    /// <summary>
    /// Gets the icon used to represent a log level.
    /// </summary>
    public static string GetLogLevelIcon(LogLevel? level) =>
        level switch
        {
            LogLevel.Trace => MoIcons.Code,
            LogLevel.Debug => MoIcons.Bug,
            LogLevel.Information => MoIcons.Info,
            LogLevel.Warning => MoIcons.Warning,
            LogLevel.Error => MoIcons.Error,
            LogLevel.Critical => MoIcons.Error,
            _ => MoIcons.Help
        };

    /// <summary>Gets the Console role representing the tracker's current mapped health.</summary>
    public static MoVisualRole GetHealthStateRole(HealthState state) => state switch
    {
        HealthState.Healthy => MoVisualRole.Success,
        HealthState.Unhealthy => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    /// <summary>
    /// Gets the icon used to represent health.
    /// </summary>
    public static string GetHealthStateIcon(HealthState state) =>
        state switch
        {
            HealthState.Healthy => MoIcons.Success,
            HealthState.Unhealthy => MoIcons.Warning,
            _ => MoIcons.Help
        };
}
