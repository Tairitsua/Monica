using Microsoft.Extensions.Localization;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Mcp.Models;
using Monica.UI.Routing;
using Monica.UI.Shared.Components.Visual;

namespace Monica.AI.UI.AgentCapabilities.State;

internal static class AgentCapabilityPresentation
{
    internal static string CapabilityLink(AgentCapabilityEntryInfo entry) => (entry.Kind == AgentCapabilityKind.Skill ? WorkbenchRoutes.AICapabilities : WorkbenchRoutes.AIMcp).TrimStart('/')
        + "?inspect=" + Uri.EscapeDataString(entry.Key);

    internal static string Transport(McpCapabilityEntry entry) =>
        (entry.ExternalProfile?.TransportMode.ToString() ?? entry.TransportKind?.ToString()) switch
        {
            "Http" => "HTTP",
            "Stdio" => "stdio",
            "Sse" => "SSE",
            var mode => mode ?? "—"
        };

    internal static bool IsReady(AgentCapabilityEntryInfo entry) => entry.IsEnabled && string.IsNullOrWhiteSpace(entry.DiscoveryError);

    internal static bool CanToggle(AgentCapabilityEntryInfo entry) =>
        entry.Kind == AgentCapabilityKind.Skill || entry.IsBuiltInEnabled || entry is McpCapabilityEntry { Origin: McpCatalogSourceKind.Publication };

    internal static bool IsSkillImplementationReady(AgentCapabilityEntryInfo entry) => entry.IsBuiltInEnabled
        && entry.DisabledReason is null or SkillCapabilityMessageCode.DisabledReason.CatalogDisabled or SkillCapabilityMessageCode.DisabledReason.EntryDisabled;

    internal static string DirectionKey(McpCapabilityEntry entry) => entry.Origin switch
    {
        McpCatalogSourceKind.ExternalClient => "Workspace:McpInbound",
        McpCatalogSourceKind.LocalServer when IsReady(entry) => "Workspace:McpDual",
        _ => "Workspace:McpOutbound"
    };

    internal static bool IsHostServed(AgentCapabilityEntryInfo entry) => entry is McpCapabilityEntry { HostExposureActive: true };

    internal static int IssueCount(IEnumerable<AgentCapabilityFileSkillSourceStatusInfo> sources) => sources.Sum(source =>
        source.Issues.Count + source.Paths.Sum(path => Math.Max(path.Exists ? 0 : 1, path.Issues.Count)));

    internal static string Standing(AgentCapabilityEntryInfo skill) => IsReady(skill) ? "available"
        : !skill.IsCatalogEnabled || !skill.IsEntryEnabled ? "disabled" : "blocked";

    internal static MoVisualRole Role(AgentCapabilityEntryInfo entry) => !string.IsNullOrWhiteSpace(entry.DiscoveryError) ? MoVisualRole.Error
        : IsReady(entry) ? MoVisualRole.Success : IsHostServed(entry) ? MoVisualRole.Third
        : entry.Kind == AgentCapabilityKind.Skill && Standing(entry) == "blocked" ? MoVisualRole.Warning
        : MoVisualRole.Neutral;

    internal static string StatusKey(AgentCapabilityEntryInfo entry) => !string.IsNullOrWhiteSpace(entry.DiscoveryError) ? "Capabilities:Administration:DiscoveryFailed"
        : IsReady(entry) ? entry.Kind == AgentCapabilityKind.Mcp ? "Workspace:AgentReady" : "Capabilities:Administration:Available"
        : IsHostServed(entry) ? "Workspace:HostServedOnly" : entry.Kind == AgentCapabilityKind.Mcp && (!entry.IsCatalogEnabled || !entry.IsEntryEnabled) ? "Workspace:Paused"
        : entry.Kind == AgentCapabilityKind.Skill && Standing(entry) == "blocked" ? "Workspace:PrerequisiteBlocked" : "Capabilities:Status:Disabled";

    internal static string SourceKey(AgentCapabilityEntryInfo entry) => entry switch
    {
        McpCapabilityEntry { Origin: McpCatalogSourceKind.LocalServer } => "Capabilities:Mcp:Source:LocalServer",
        McpCapabilityEntry { Origin: McpCatalogSourceKind.Publication } => "Capabilities:Mcp:Source:Publication",
        McpCapabilityEntry { Origin: McpCatalogSourceKind.ExternalClient } => "Capabilities:Mcp:Source:ExternalClient",
        _ => entry.SourceKind == AgentCapabilitySourceKind.ExternalFile ? "Capabilities:Skill:External" : "Capabilities:Administration:CodeDefined"
    };

    internal static string? FormatDisabledReason(IStringLocalizer localizer, AgentCapabilityEntryInfo entry)
    {
        if (entry is McpCapabilityEntry { Origin: McpCatalogSourceKind.ExternalClient, IsBuiltInEnabled: false } client)
            return localizer[client.IsUserManaged ? "Catalog:AgentHelp" : "Catalog:AccessCode"];
        if (entry.DisabledReason is not { } reason) return null;
        if (SkillCapabilityMessageCode.DisabledReason.TryParseRequiredModulesMissing(reason, out var modules))
            return localizer["Capabilities:Skill:DisabledReason:RequiredModulesMissing", modules];
        var key = reason switch
        {
            SkillCapabilityMessageCode.DisabledReason.ImplementationDisabled => "Capabilities:Skill:DisabledReason:ImplementationDisabled",
            SkillCapabilityMessageCode.DisabledReason.ReadOnlyFileAccessNoRoots => "Capabilities:Skill:DisabledReason:ReadOnlyFileAccessNoRoots",
            SkillCapabilityMessageCode.DisabledReason.CatalogDisabled => "Capabilities:Skill:DisabledReason:CatalogDisabled",
            SkillCapabilityMessageCode.DisabledReason.EntryDisabled => "Capabilities:Skill:DisabledReason:EntryDisabled",
            McpCapabilityMessageCode.DisabledReason.NotAgentTool => "Capabilities:Mcp:DisabledReason:NotAgentTool",
            McpCapabilityMessageCode.DisabledReason.CatalogDisabled => "Capabilities:Mcp:DisabledReason:CatalogDisabled",
            McpCapabilityMessageCode.DisabledReason.EntryDisabled => "Capabilities:Mcp:DisabledReason:EntryDisabled",
            _ => null
        };
        return key is null ? reason : localizer[key];
    }

    internal static string Connectivity(IStringLocalizer localizer, McpConnectivityTestResult result) => result.Message switch
    {
        McpCapabilityMessageCode.Connectivity.ConnectedToEndpoint => localizer["Capabilities:Mcp:Connectivity:ConnectedToEndpoint", result.ToolCount],
        McpCapabilityMessageCode.Connectivity.ConnectedAndListedTools => localizer["Capabilities:Mcp:Connectivity:ConnectedAndListedTools", result.ToolCount],
        McpCapabilityMessageCode.Connectivity.LocalHttpDisplayUrlMissing => localizer["Capabilities:Mcp:Connectivity:LocalHttpDisplayUrlMissing", result.ToolCount],
        McpCapabilityMessageCode.Connectivity.LocalStdioInProcessReady => localizer["Capabilities:Mcp:Connectivity:LocalStdioInProcessReady", result.ToolCount],
        McpCapabilityMessageCode.Connectivity.LocalServerNotExposedAtStartup => localizer["Capabilities:Mcp:Connectivity:LocalServerNotExposedAtStartup"],
        _ => result.Message
    };
}
