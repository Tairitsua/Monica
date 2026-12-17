using Microsoft.AspNetCore.Components;
using Monica.JobScheduler.Seeder.Models;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.JobScheduler.UI.UISeeder.Support;

/// <summary>
/// Maps Seeder diagnostics states onto shared semantic presentation roles.
/// </summary>
public static class SeederDisplay
{
    internal static string Tone(SeederStatus status) => status switch
    {
        SeederStatus.Succeeded => "success",
        SeederStatus.Failed => "error",
        SeederStatus.Blocked => "warning",
        SeederStatus.Running => "info",
        SeederStatus.Held => "third",
        SeederStatus.Disabled => "disabled",
        _ => "neutral"
    };

    internal static string Tone(SeederAttemptStatus status) => status switch
    {
        SeederAttemptStatus.Succeeded => "success",
        SeederAttemptStatus.Failed => "error",
        SeederAttemptStatus.Running => "info",
        _ => "neutral"
    };

    internal static string Tone(SeederReadinessStatus status) => status switch
    {
        SeederReadinessStatus.Healthy => "success",
        SeederReadinessStatus.Degraded => "warning",
        _ => "error"
    };

    internal static string Tone(SeederRunStatus status) => status switch
    {
        SeederRunStatus.Succeeded => "success",
        SeederRunStatus.CompletedWithFailures or SeederRunStatus.Aborting => "warning",
        SeederRunStatus.Aborted => "error",
        SeederRunStatus.Waiting or SeederRunStatus.Running => "info",
        SeederRunStatus.Held => "third",
        _ => "neutral"
    };

    internal static string ToneColor(string tone) => tone switch
    {
        "success" => "var(--mo-color-success)",
        "error" => "var(--mo-color-error)",
        "warning" => "var(--mo-color-warning)",
        "info" => "var(--mo-color-info)",
        "primary" => "var(--mo-color-accent)",
        "third" => "var(--mo-color-role-third)",
        _ => "var(--mo-color-text-muted)"
    };

    internal static MoVisualRole FilterRole(SeederStatus status) => status switch
    {
        SeederStatus.Succeeded => MoVisualRole.Success,
        SeederStatus.Failed => MoVisualRole.Error,
        SeederStatus.Blocked => MoVisualRole.Warning,
        SeederStatus.Running => MoVisualRole.Info,
        SeederStatus.Held => MoVisualRole.Secondary,
        _ => MoVisualRole.Neutral
    };

    internal static string ShortName(string typeName) => typeName[(typeName.LastIndexOf('.') + 1)..];

    internal static string EvidenceUrl(NavigationManager navigation, string? typeName) =>
        navigation.GetUriWithQueryParameters(new Dictionary<string, object?> { ["seeder"] = typeName });

    /// <summary>Gets the stable DOM identifier for a Seeder's detail trigger.</summary>
    public static string DetailsTriggerId(string seederTypeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(seederTypeName);
        return $"seeder-details-trigger-{Uri.EscapeDataString(seederTypeName)}";
    }

    /// <summary>Gets whether a run state requires one-second polling.</summary>
    public static bool IsActive(SeederRunStatus status) => status is
        SeederRunStatus.Waiting or SeederRunStatus.Running or SeederRunStatus.Aborting;

    /// <summary>Gets the alert role for an overall run status.</summary>
    public static MoVisualRole Role(SeederRunStatus status) => status switch
    {
        SeederRunStatus.Succeeded => MoVisualRole.Success,
        SeederRunStatus.CompletedWithFailures => MoVisualRole.Warning,
        SeederRunStatus.Aborting => MoVisualRole.Warning,
        SeederRunStatus.Aborted => MoVisualRole.Error,
        SeederRunStatus.Cancelled => MoVisualRole.Warning,
        SeederRunStatus.Waiting => MoVisualRole.Info,
        SeederRunStatus.Running => MoVisualRole.Info,
        SeederRunStatus.Held => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Gets the icon for an overall run status.</summary>
    public static string Icon(SeederRunStatus status) => status switch
    {
        SeederRunStatus.Waiting => MoIcons.Hourglass,
        SeederRunStatus.Running => MoIcons.Refresh,
        SeederRunStatus.Aborting => MoIcons.CancelSchedule,
        SeederRunStatus.Succeeded => MoIcons.Success,
        SeederRunStatus.CompletedWithFailures => MoIcons.Warning,
        SeederRunStatus.Aborted => MoIcons.Error,
        SeederRunStatus.Cancelled => MoIcons.Error,
        SeederRunStatus.Held => MoIcons.Clock,
        _ => MoIcons.Help
    };

    /// <summary>Gets the presentation role for a seeder status.</summary>
    public static MoVisualRole Role(SeederStatus status) => status switch
    {
        SeederStatus.Pending => MoVisualRole.Neutral,
        SeederStatus.Running => MoVisualRole.Info,
        SeederStatus.Succeeded => MoVisualRole.Success,
        SeederStatus.Failed => MoVisualRole.Error,
        SeederStatus.Blocked => MoVisualRole.Warning,
        SeederStatus.Cancelled => MoVisualRole.Neutral,
        SeederStatus.Held => MoVisualRole.Info,
        SeederStatus.Disabled => MoVisualRole.Neutral,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Gets the icon for a seeder status.</summary>
    public static string Icon(SeederStatus status) => status switch
    {
        SeederStatus.Pending => MoIcons.Clock,
        SeederStatus.Running => MoIcons.PlayCircle,
        SeederStatus.Succeeded => MoIcons.Success,
        SeederStatus.Failed => MoIcons.Error,
        SeederStatus.Blocked => MoIcons.Ban,
        SeederStatus.Cancelled => MoIcons.Error,
        SeederStatus.Held => MoIcons.Clock,
        SeederStatus.Disabled => MoIcons.Ban,
        _ => MoIcons.Help
    };

    /// <summary>Gets the presentation role for an attempt status.</summary>
    public static MoVisualRole Role(SeederAttemptStatus status) => status switch
    {
        SeederAttemptStatus.Running => MoVisualRole.Info,
        SeederAttemptStatus.Succeeded => MoVisualRole.Success,
        SeederAttemptStatus.Failed => MoVisualRole.Error,
        SeederAttemptStatus.Cancelled => MoVisualRole.Neutral,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Gets the presentation role for readiness criticality.</summary>
    public static MoVisualRole Role(SeederCriticality criticality) => criticality switch
    {
        SeederCriticality.Required => MoVisualRole.Primary,
        SeederCriticality.Optional => MoVisualRole.Secondary,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Gets the presentation role for failure behavior.</summary>
    public static MoVisualRole Role(SeederFailureBehavior behavior) => behavior switch
    {
        SeederFailureBehavior.ContinueAndRecord => MoVisualRole.Info,
        SeederFailureBehavior.FailFast => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Gets the presentation role for Seeder readiness.</summary>
    public static MoVisualRole Role(SeederReadinessStatus status) => status switch
    {
        SeederReadinessStatus.Healthy => MoVisualRole.Success,
        SeederReadinessStatus.Degraded => MoVisualRole.Warning,
        SeederReadinessStatus.Unhealthy => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    /// <summary>Gets the icon for Seeder readiness.</summary>
    public static string Icon(SeederReadinessStatus status) => status switch
    {
        SeederReadinessStatus.Healthy => MoIcons.Success,
        SeederReadinessStatus.Degraded => MoIcons.Warning,
        SeederReadinessStatus.Unhealthy => MoIcons.Error,
        _ => MoIcons.Help
    };
}
