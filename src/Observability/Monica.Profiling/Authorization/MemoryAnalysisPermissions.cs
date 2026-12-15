namespace Monica.Modules;

/// <summary>Operational permissions for MemoryAnalysis.</summary>
public static class MemoryAnalysisPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "MemoryAnalysis";

    /// <summary>Inspect process memory and existing GC statistics without forcing collection.</summary>
    public const string View = "MemoryAnalysis.View";
}
