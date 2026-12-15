namespace Monica.Modules;

/// <summary>Operational permissions for ExecutionTiming.</summary>
public static class ExecutionTimingPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ExecutionTiming";

    /// <summary>Read running operations and timing statistics.</summary>
    public const string View = "ExecutionTiming.View";
}
