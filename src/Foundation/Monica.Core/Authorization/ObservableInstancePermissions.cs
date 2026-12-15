namespace Monica.Modules;

/// <summary>Independent operational permissions for ObservableInstance.</summary>
public static class ObservableInstancePermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ObservableInstance";
    /// <summary>Inspect observable instances, history and exceptions.</summary>
    public const string View = "ObservableInstance.View";
    /// <summary>Clear collected instance history.</summary>
    public const string ClearHistory = "ObservableInstance.ClearHistory";
}
