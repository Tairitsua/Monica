using System.Collections.Frozen;
using System.Collections.Immutable;
using ModelContextProtocol.Server;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Internal;

/// <summary>The local MCP transport exposure fixed for one host startup.</summary>
internal sealed class McpHostExposureSnapshot(
    FrozenDictionary<string, LocalMcpServerEntry> httpServers,
    ImmutableArray<LocalMcpServerEntry> stdioServers,
    McpServerDefinition? stdioImplementation,
    string? stdioInstructions,
    ImmutableArray<McpServerTool> stdioTools)
{
    internal static McpHostExposureSnapshot Empty { get; } = new(
        Array.Empty<LocalMcpServerEntry>().ToFrozenDictionary(
            entry => entry.Definition.Name, StringComparer.OrdinalIgnoreCase),
        [], null, null, []);

    internal FrozenDictionary<string, LocalMcpServerEntry> HttpServers { get; } = httpServers;

    internal IReadOnlyList<LocalMcpServerEntry> StdioServers { get; } = stdioServers;

    // Keep immutable definition metadata and tool membership, not mutable SDK server options or collections.
    internal McpServerDefinition? StdioImplementation { get; } = stdioImplementation;

    internal string? StdioInstructions { get; } = stdioInstructions;

    internal ImmutableArray<McpServerTool> StdioTools { get; } = stdioTools;

    internal bool HasExposedHttpServers => HttpServers.Count > 0;

    internal bool HasExposedStdioServers => StdioServers.Count > 0;

    internal bool IsServerExposed(string name)
    {
        return HttpServers.ContainsKey(name) || StdioServers.Any(
            entry => string.Equals(entry.Definition.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
