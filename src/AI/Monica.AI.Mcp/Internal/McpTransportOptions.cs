using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Internal;

/// <summary>Projects exposed metadata into transport-owned SDK options.</summary>
internal static class McpTransportOptions
{
    internal static void Apply(
        McpServerOptions options,
        McpServerDefinition definition,
        string? instructions,
        IEnumerable<McpServerTool> tools)
    {
        options.ServerInfo = new Implementation
        {
            Name = definition.Name,
            Title = string.IsNullOrWhiteSpace(definition.Title) ? null : definition.Title,
            Version = definition.Version,
            Description = definition.Description,
            WebsiteUrl = definition.WebsiteUrl
        };
        options.ServerInstructions = string.IsNullOrWhiteSpace(instructions) ? null : instructions;
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in tools)
        {
            collection.Add(tool);
        }

        options.ToolCollection = collection;
    }
}
