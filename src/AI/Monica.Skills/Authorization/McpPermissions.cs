namespace Monica.Modules;

/// <summary>Independent operational permissions for Mcp.</summary>
public static class McpPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Mcp";
    /// <summary>Invoke the HTTP MCP transport.</summary>
    public const string Invoke = "Mcp.Invoke";
    /// <summary>Inspect MCP catalog metadata.</summary>
    public const string View = "Mcp.View";
    /// <summary>Manage MCP profiles, probe connections and export skill packs.</summary>
    public const string Manage = "Mcp.Manage";
}
