namespace Monica.Modules;

/// <summary>Operational permissions for OpenTelemetry.</summary>
public static class OpenTelemetryPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "OpenTelemetry";

    /// <summary>Inspect metric snapshots, series tags and Prometheus samples.</summary>
    public const string View = "OpenTelemetry.View";
}
