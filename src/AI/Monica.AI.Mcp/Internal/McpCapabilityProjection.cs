using System.Text.Json;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.AgentCapabilities.Services;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Internal;

internal static class McpCapabilityProjection
{
    internal static AgentCapabilityEntryInfo ToCapabilityInfo(McpCatalogEntryInfo entry)
    {
        return new McpCapabilityEntry(entry,
            entry.Tools.Select(tool =>
            {
                var schema = TryParseSchema(tool.ParametersSchemaJson);
                return new AgentCapabilityToolInfo(
                    tool.Name,
                    tool.Description,
                    tool.IsAgentToolEnabled,
                    tool.ParametersSchemaJson,
                    AgentCapabilitySchemaParser.ParseParameters(schema));
            }).ToList());
    }

    internal static string? ResolveDisabledReason(
        bool builtInEnabled,
        bool catalogEnabled,
        bool entryEnabled,
        string? discoveryError = null)
    {
        if (!string.IsNullOrWhiteSpace(discoveryError)) return discoveryError;
        if (!builtInEnabled) return McpCapabilityMessageCode.DisabledReason.NotAgentTool;
        if (!catalogEnabled) return McpCapabilityMessageCode.DisabledReason.CatalogDisabled;
        return entryEnabled ? null : McpCapabilityMessageCode.DisabledReason.EntryDisabled;
    }

    private static JsonElement? TryParseSchema(string? schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
        {
            return null;
        }

        using var document = JsonDocument.Parse(schemaJson);
        return document.RootElement.Clone();
    }
}
