namespace Monica.Modules;

/// <summary>Independent operational permissions for ExecutionPipeline.</summary>
public static class ExecutionPipelinePermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ExecutionPipeline";
    /// <summary>Inspect execution behaviors and plans.</summary>
    public const string View = "ExecutionPipeline.View";
}
