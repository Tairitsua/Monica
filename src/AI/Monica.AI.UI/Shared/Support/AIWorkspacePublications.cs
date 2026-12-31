using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.Core.Authorization;
using Monica.Core.Results;
using Monica.Modules;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Reads only this host’s authorized startup manifests. The runtime switches come from the capability snapshot.</summary>
internal sealed class AIWorkspacePublications(McpFacade mcp, IPermissionAuthorizer access)
{
    internal async Task<IReadOnlyDictionary<string, ToolManifest>> ReadAsync(AgentCapabilityManagementInfo management, CancellationToken ct)
    {
        var manifests = new Dictionary<string, ToolManifest>(StringComparer.OrdinalIgnoreCase);
        if (management.McpEntries.Count == 0 || !(await access.AuthorizeAsync(McpPermissions.Manage, ct: ct)).IsAllowed)
            return manifests;

        foreach (var service in management.McpEntries.OfType<McpCapabilityEntry>().Where(e => e.Origin != McpCatalogSourceKind.ExternalClient))
        {
            var result = await mcp.GetToolManifestAsync(service.Name, ct);
            if (result.IsSuccess() && result.Data is { } manifest) manifests[service.Name] = manifest;
        }
        return manifests;
    }
}
