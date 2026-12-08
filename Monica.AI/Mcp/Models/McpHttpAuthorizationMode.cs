namespace Monica.AI.Mcp.Models;

/// <summary>Controls authorization for Monica-hosted HTTP MCP endpoints.</summary>
public enum McpHttpAuthorizationMode
{
    /// <summary>No authorization choice has been made. Exposing any HTTP MCP server fails startup.</summary>
    Unconfigured = 0,

    /// <summary>Requires the host's default or explicitly named ASP.NET Core authorization policy.</summary>
    RequireAuthorization = 1,

    /// <summary>Explicitly allows anonymous requests, bypassing the ASP.NET Core fallback policy.</summary>
    AllowAnonymous = 2
}
