namespace Monica.Modules;

/// <summary>Operational permissions declared by HealthCheck.</summary>
public static class HealthCheckPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "HealthCheck";

    /// <summary>Inspect detailed host and role health.</summary>
    public const string View = "HealthCheck.View";
}
