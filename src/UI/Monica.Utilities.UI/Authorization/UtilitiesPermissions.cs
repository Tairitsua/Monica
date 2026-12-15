namespace Monica.Modules;

/// <summary>Operational permissions for Utilities.</summary>
public static class UtilitiesPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Utilities";

    /// <summary>Transform text and JSON.</summary>
    public const string TextTransform = "Utilities.TextTransform";

    /// <summary>Run outbound connectivity probes from the host.</summary>
    public const string ConnectivityProbe = "Utilities.ConnectivityProbe";
}
