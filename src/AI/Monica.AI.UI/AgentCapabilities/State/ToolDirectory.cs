using Monica.AI.Mcp.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.UI.AgentCapabilities.State;

internal sealed record DirectoryTool(string Id, string Name, string Origin, string Owner, string State,
    string? Description, string? Input, string? Output, ToolManifestEntry? Contract = null, ToolChange? Change = null)
{
    internal bool Matches(string query) =>
        Name.Contains(query, StringComparison.OrdinalIgnoreCase) || Owner.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Id.Contains(query, StringComparison.OrdinalIgnoreCase) || Contract?.Method.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        Contract?.Permission?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        Contract?.Route?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}

internal static class ToolDirectory
{
    internal static IEnumerable<DirectoryTool> Assistant(AgentCapabilityManagementInfo snapshot)
    {
        foreach (var item in snapshot.NativeTools)
            yield return new(item.Id, item.Name, "Native", item.Skill ?? "UseTools", item.IsEnabled ? "Enabled" : "Paused",
                item.Description, item.InputSchema?.GetRawText(), item.OutputSchema?.GetRawText());
        foreach (var entry in snapshot.McpEntries.OfType<McpCapabilityEntry>().Where(e => e.Origin != McpCatalogSourceKind.Publication))
        {
            foreach (var tool in entry.Tools)
            {
                var origin = entry.Origin == McpCatalogSourceKind.ExternalClient ? "External" : "Local";
                yield return new($"{entry.Key}/{tool.Name}", tool.Name, origin, entry.Name,
                    AgentCapabilityPresentation.IsReady(entry) && tool.IsEnabled ? "Enabled" : "Paused",
                    tool.Description, tool.ParametersSchemaJson, null);
            }
        }
    }

    internal static IEnumerable<DirectoryTool> Project(AgentCapabilityManagementInfo snapshot, string endpoint, ToolManifest manifest)
    {
        var server = snapshot.McpEntries.OfType<McpCapabilityEntry>().Single(e => e.Name == endpoint);
        var live = server.HostExposureActive == true && server.IsCatalogEnabled && server.IsEntryEnabled;
        var active = snapshot.Skills.Where(skill => skill.IsEnabled).Select(skill => skill.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Entries)
        {
            var enabled = live && (item.Origin != ToolOrigin.Skill || active.Contains(item.Owner));
            yield return Contract(item, item.Disposition != ToolDisposition.Published ? "Omitted" : enabled ? "Enabled" : "Paused");
        }
    }

    internal static DirectoryTool Difference(ToolChange diff) =>
        Contract((diff.After ?? diff.Before)!, diff.Before is null ? "Added" : diff.After is null ? "Removed" : "Changed") with { Change = diff };

    private static DirectoryTool Contract(ToolManifestEntry item, string state) => new(item.Id, item.Name, item.Origin.ToString(),
        item.Owner, state, item.Description, item.InputSchema?.GetRawText(), item.OutputSchema?.GetRawText(), item);
}
