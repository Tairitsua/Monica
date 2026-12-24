namespace Monica.Modules;

/// <summary>Independent operational permissions for ObservableInstance.</summary>
public static class ObservableInstancePermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ObservableInstance";
    /// <summary>Inspect observable instances, history and exceptions.</summary>
    public const string View = "ObservableInstance.View";
    /// <summary>Inspect unassigned host logs, independent of access to owner-scoped evidence.</summary>
    public const string ViewUnassigned = "ObservableInstance.ViewUnassigned";
    /// <summary>Clear retained instance exceptions without resetting counters or state.</summary>
    public const string ClearHistory = "ObservableInstance.ClearHistory";
}
