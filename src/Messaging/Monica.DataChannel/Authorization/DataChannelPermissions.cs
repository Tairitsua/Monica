namespace Monica.Modules;

/// <summary>Operational permissions for DataChannel.</summary>
public static class DataChannelPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "DataChannel";

    /// <summary>Inspect channel status and retained errors.</summary>
    public const string View = "DataChannel.View";

    /// <summary>Start, stop, restart or reinitialize channels.</summary>
    public const string Operate = "DataChannel.Operate";

    /// <summary>Clear retained channel history.</summary>
    public const string Manage = "DataChannel.Manage";

    /// <summary>Inspect captured messages and control live debug middleware.</summary>
    public const string Debug = "DataChannel.Debug";
}
