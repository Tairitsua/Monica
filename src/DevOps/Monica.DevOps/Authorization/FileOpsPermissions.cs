namespace Monica.Modules;

/// <summary>Independent operational permissions for FileOps.</summary>
public static class FileOpsPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "FileOps";
    /// <summary>Browse the host workspace, inspect text and read runtime policy.</summary>
    public const string View = "FileOps.View";
    /// <summary>Download files and archives.</summary>
    public const string Download = "FileOps.Download";
    /// <summary>Save text, create directories and upload files.</summary>
    public const string Write = "FileOps.Write";
    /// <summary>Delete workspace entries.</summary>
    public const string Delete = "FileOps.Delete";
    /// <summary>Change host workspace roots and limits.</summary>
    public const string ManagePolicy = "FileOps.ManagePolicy";
}
